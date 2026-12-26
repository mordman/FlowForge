using System.Diagnostics;
using System.Text;

namespace FlowForge.Sandbox;

/// <summary>Результат изолированного запуска.</summary>
public sealed record SandboxOutcome(
    int ExitCode, string Stdout, string Stderr, bool TimedOut, long DurationMs);

/// <summary>Изолированный запуск процессов (§9 Sandbox, §13): без контейнера
/// (контейнер — M5), но с реальными ограничениями уровня ОС: чистый env
/// (только PATH/LANG/HOME → временный каталог), временный рабочий каталог,
/// таймаут с убийством всего дерева процессов, RAM-лимит через prlimit --as,
/// лимит вывода. Сеть/fs вне temp не ограничены — известно ограничение,
/// документировано (полная изоляция — контейнер, M5).</summary>
public sealed class SandboxRunner(IConfiguration config)
{
    private const int MaxOutputChars = 256 * 1024;
    private static readonly string? PrlimitPath =
        File.Exists("/usr/bin/prlimit") ? "/usr/bin/prlimit" : null;

    private int MaxRamMb => Math.Max(64, config.GetValue("FlowForge:Sandbox:MaxRamMb", 512));

    public Task<SandboxOutcome> RunPythonAsync(
        string code, string? stdin, int timeoutMs, CancellationToken ct = default)
        // -X utf8: -I (isolated) игнорирует PYTHONUTF8, а без UTF-8-режима stdio идёт в OEM-кодировке
        => RunCoreAsync("python3", ["-I", "-B", "-X", "utf8", "main.py"],
            scriptFile: code, stdin, timeoutMs, ct);

    public Task<SandboxOutcome> RunProcessAsync(
        string command, IReadOnlyList<string> args, string? stdin, int timeoutMs,
        CancellationToken ct = default)
        => RunCoreAsync(command, [.. args], scriptFile: null, stdin, timeoutMs, ct);

    private async Task<SandboxOutcome> RunCoreAsync(
        string command, IReadOnlyList<string> args, string? scriptFile,
        string? stdin, int timeoutMs, CancellationToken ct)
    {
        var stopwatch = Stopwatch.StartNew();
        var workDir = Directory.CreateTempSubdirectory("ff-sandbox-");
        try
        {
            if (scriptFile is not null)
                await File.WriteAllTextAsync(Path.Combine(workDir.FullName, "main.py"),
                    scriptFile, ct);

            var psi = new ProcessStartInfo
            {
                UseShellExecute = false,
                WorkingDirectory = workDir.FullName,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                RedirectStandardInput = stdin is not null,
                CreateNoWindow = true,
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8,
            };
            foreach (var argument in args)
                psi.ArgumentList.Add(argument);

            if (PrlimitPath is not null)
            {
                // RAM-лимит потомка: prlimit применяет rlimit к себе и exec-ает команду
                psi.FileName = PrlimitPath;
                // prlimit [options] -- command args: -- обязательно ПЕРЕД командой
                psi.ArgumentList.Insert(0, command);
                psi.ArgumentList.Insert(0, "--");
                psi.ArgumentList.Insert(0, $"--as={(long)MaxRamMb * 1024 * 1024}");
            }
            else
            {
                psi.FileName = command;   // без prlimit — без RAM-лимита (не-Linux хосты)
            }

            psi.EnvironmentVariables.Clear();   // секреты платформы не видны скрипту
            // ExpandEnvironmentVariables: литералы %…% в PATH вызывают warning Python 3.14 в stderr
            psi.EnvironmentVariables["PATH"] = Environment.ExpandEnvironmentVariables(
                Environment.GetEnvironmentVariable("PATH") ?? "/usr/bin:/bin");
            psi.EnvironmentVariables["LANG"] = "C.UTF-8";
            psi.EnvironmentVariables["HOME"] = workDir.FullName;
            psi.EnvironmentVariables["PYTHONUTF8"] = "1";   // UTF-8 stdio и на Windows (иначе OEM-кодировка)
            // Python 3.14 на Windows требует %LocalAppData%/%AppData% — даём sandbox-локальные
            psi.EnvironmentVariables["LOCALAPPDATA"] = workDir.FullName;
            psi.EnvironmentVariables["APPDATA"] = workDir.FullName;

            using var process = new Process { StartInfo = psi };
            process.Start();

            if (stdin is not null)
            {
                await process.StandardInput.WriteAsync(stdin);
                await process.StandardInput.FlushAsync();
                process.StandardInput.Close();
            }

            var stdoutTask = ReadLimitedAsync(process.StandardOutput);
            var stderrTask = ReadLimitedAsync(process.StandardError);
            var timedOut = false;

            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeoutCts.CancelAfter(TimeSpan.FromMilliseconds(Math.Max(200, timeoutMs)));
            try
            {
                await process.WaitForExitAsync(timeoutCts.Token);
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                timedOut = true;
                try { process.Kill(entireProcessTree: true); }
                catch { /* уже мёртв */ }
                await process.WaitForExitAsync(CancellationToken.None);
            }

            var stdout = await stdoutTask;
            var stderr = await stderrTask;
            return new SandboxOutcome(
                process.ExitCode, stdout, stderr, timedOut, stopwatch.ElapsedMilliseconds);
        }
        finally
        {
            try { workDir.Delete(recursive: true); } catch { /* не критично */ }
        }
    }

    private static async Task<string> ReadLimitedAsync(StreamReader reader)
    {
        var builder = new StringBuilder();
        var buffer = new char[8192];
        while (true)
        {
            var read = await reader.ReadAsync(buffer, 0, buffer.Length);
            if (read == 0) break;
            builder.Append(buffer, 0, read);
            if (builder.Length >= MaxOutputChars)
                return builder.ToString(0, MaxOutputChars) + "\n…[вывод обрезан 256 КБ]";
        }
        return builder.ToString();
    }
}
