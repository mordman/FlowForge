// FlowForge.Sandbox — сервис изолированного исполнения (§9, M4.3): SCR.Python
// (sandbox-контейнер §4 SCR-03; контейнерная изоляция — M5, здесь — уровень ОС)
// и SCR.RunProcess (внешний exe §4 SCR-05). Ограничения: таймаут, RAM (prlimit),
// чистый env, temp-cwd, лимит вывода, whitelist команд для /process.

using System.Text.Json.Nodes;
using FlowForge.Sandbox;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddSingleton<SandboxRunner>();

var app = builder.Build();

var api = app.MapGroup("/api/v1").WithTags("FlowForge Sandbox");

api.MapPost("/python", async (JsonObject body, SandboxRunner runner) =>
{
    var code = body["code"]?.ToString() ?? "";
    if (code.Length == 0)
        return Results.BadRequest(new { error = "нужен code" });
    var timeoutMs = Math.Clamp((int?)body["timeoutMs"] ?? 5_000, 200, 60_000);
    var outcome = await runner.RunPythonAsync(code, body["stdin"]?.ToString(), timeoutMs);
    return Results.Ok(outcome);
});

api.MapPost("/process", async (JsonObject body, SandboxRunner runner, IConfiguration config) =>
{
    var command = body["command"]?.ToString() ?? "";
    if (command.Length == 0)
        return Results.BadRequest(new { error = "нужен command" });
    var allowed = (config["FlowForge:Sandbox:AllowedCommands"] ?? "python3,echo,cat")
        .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
    if (!allowed.Contains(command))
        return Results.StatusCode(403);   // deny-by-default: только whitelist из конфига
    var args = (body["args"] as JsonArray ?? new JsonArray())
            .Select(node => node?.ToString() ?? "").ToArray();
    var timeoutMs = Math.Clamp((int?)body["timeoutMs"] ?? 5_000, 200, 60_000);
    var outcome = await runner.RunProcessAsync(command, args, body["stdin"]?.ToString(), timeoutMs);
    return Results.Ok(outcome);
});

app.MapGet("/healthz", () => Results.Ok(new
{
    service = "FlowForge.Sandbox",
    stage = "M4.3",
    limits = "таймаут, RAM prlimit, чистый env, temp-cwd, вывод 256 КБ; контейнер — M5",
}));

await app.RunAsync();

public partial class Program { }
