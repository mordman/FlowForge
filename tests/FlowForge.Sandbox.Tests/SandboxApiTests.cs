using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Mvc.Testing;
using Xunit;

namespace FlowForge.Sandbox.Tests;

/// <summary>M4.3 — Sandbox-сервис: изоляция уровня ОС (без контейнера — M5).</summary>
public sealed class SandboxApiTests
{
    private static WebApplicationFactory<Program> CreateFactory()
        => new WebApplicationFactory<Program>().WithWebHostBuilder(_ => { });

    private static async Task<JsonObject> PostAsync(HttpClient client, string url, object body)
    {
        var response = await client.PostAsJsonAsync(url, body);
        Assert.True(response.IsSuccessStatusCode,
            $"{url}: {(int)response.StatusCode} {await response.Content.ReadAsStringAsync()}");
        return JsonNode.Parse(await response.Content.ReadAsStringAsync())!.AsObject();
    }

    [Fact]
    public async Task Python_runs_code_and_returns_stdout_and_json()
    {
        using var factory = CreateFactory();
        using var client = factory.CreateClient();

        var outcome = await PostAsync(client, "/api/v1/python", new
        {
            code = "x = 40 + 2\nprint(x)\nprint('{\"x\": ' + str(x) + '}')",
            timeoutMs = 5000,
        });

        Assert.Equal(0, (int)outcome["exitCode"]!);
        Assert.Equal("42\n{\"x\": 42}\n", ((string?)outcome["stdout"]!).Replace("\r\n", "\n"));
        Assert.Equal("", (string?)outcome["stderr"]!);
        Assert.False((bool)outcome["timedOut"]!);
    }

    [Fact]
    public async Task Python_timeout_kills_process_tree()
    {
        using var factory = CreateFactory();
        using var client = factory.CreateClient();

        var outcome = await PostAsync(client, "/api/v1/python", new
        {
            code = "import time\ntime.sleep(30)",
            timeoutMs = 700,
        });

        Assert.True((bool)outcome["timedOut"]!);
        Assert.True((long)outcome["durationMs"]! < 10_000);   // убит быстро, не 30с
        Assert.Equal("", (string?)outcome["stdout"]!);
    }

    [Fact]
    public async Task Python_env_is_clean_and_cwd_is_temp()
    {
        using var factory = CreateFactory();
        using var client = factory.CreateClient();

        // секретные переменные окружения платформы не видны; cwd — временный каталог
        var outcome = await PostAsync(client, "/api/v1/python", new
        {
            code = """
                import os, json
                leaks = [k for k in os.environ if "TOKEN" in k.upper() or k.startswith(("GH_", "FF_"))]
                print(json.dumps({"cwd": os.getcwd(), "leaks": leaks, "has_path": "PATH" in os.environ}))
                """,
            timeoutMs = 5000,
        });
        var stdout = (string?)outcome["stdout"]!;
        var info = JsonNode.Parse(stdout.Trim())!.AsObject();

        Assert.Empty(info["leaks"]!.AsArray());
        Assert.True((bool)info["has_path"]!);
        Assert.Contains("ff-sandbox-", (string?)info["cwd"]!);   // изолированный cwd
    }

    [Fact]
    public async Task Python_stderr_is_captured_and_output_truncated()
    {
        using var factory = CreateFactory();
        using var client = factory.CreateClient();

        var error = await PostAsync(client, "/api/v1/python", new
        { code = "import sys\nprint('в поток ошибок', file=sys.stderr)", timeoutMs = 5000 });
        Assert.Contains("в поток ошибок", (string?)error["stderr"]!);

        var big = await PostAsync(client, "/api/v1/python", new
        { code = "print('А' * 300000)", timeoutMs = 15_000 });
        Assert.True(((string?)big["stdout"]!).Length < 300_000);
        Assert.Contains("обрезан", (string?)big["stdout"]!);
    }

    [Fact]
    public async Task Process_runs_whitelisted_command_and_maps_exit_code()
    {
        using var factory = CreateFactory();
        using var client = factory.CreateClient();

        // echo — builtin cmd.exe, не exe: на Windows whitelisted-команда — python3
        var (command, args) = OperatingSystem.IsWindows()
            ? ("python3", new[] { "-c", "print('привет мир')" })
            : ("echo", new[] { "привет", "мир" });
        var outcome = await PostAsync(client, "/api/v1/process", new
        { command, args, timeoutMs = 5000 });

        Assert.Equal(0, (int)outcome["exitCode"]!);
        Assert.Equal("привет мир\n", ((string?)outcome["stdout"]!).Replace("\r\n", "\n"));

        var failed = await PostAsync(client, "/api/v1/process", new
        { command = "python3", args = new[] { "-I", "-B", "-c", "raise SystemExit(3)" },
           timeoutMs = 5000 });
        Assert.Equal(3, (int)failed["exitCode"]!);
    }

    [Fact]
    public async Task Process_denies_commands_outside_whitelist()
    {
        using var factory = CreateFactory();
        using var client = factory.CreateClient();

        var response = await client.PostAsJsonAsync("/api/v1/process",
            new { command = "rm", args = new[] { "-rf", "/" } });

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);   // deny-by-default
    }
}
