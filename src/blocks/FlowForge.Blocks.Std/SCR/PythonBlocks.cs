using System.Text;
using System.Text.Json.Nodes;
using FlowForge.Blocks;
using FlowForge.Expressions;

namespace FlowForge.Blocks.Std;

/// <summary>SCR-03 Python (§4): исполнение кода в Sandbox-сервисе. Изоляция —
/// уровень ОС (python3 -I, чистый env, temp-cwd, таймаут, RAM prlimit);
/// контейнер — M5. Выход: exitCode/stdout/stderr (+ result — если последняя
/// строка stdout — JSON-объект). timedOut — исключение (политика блока).</summary>
[Block("SCR.Python", "1.0.0", Category = "SCR", DisplayName = "Python (sandbox)")]
public sealed class PythonBlock : IBlock
{
    private static readonly ExpressionEngine Engine = new();
    public string TypeId => "SCR.Python";
    public string Version => "1.0.0";

    public BlockSchema Schema => new(TypeId, Version, BlockSchemas.Parse("""
        {
          "type": "object",
          "properties": {
            "code": { "type": "string", "title": "Код Python" },
            "stdin": { "type": "string", "title": "Stdin (выражение; иначе JSON входного item)" },
            "timeoutMs": { "type": "integer", "default": 5000, "title": "Таймаут, мс" },
            "url": { "type": "string", "default": "http://localhost:8091", "title": "Sandbox-сервис" }
          },
          "required": ["code"]
        }
        """));

    public async Task<BlockResult> ExecuteAsync(BlockContext ctx, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var code = ctx.Config.Get<string>("code")
            ?? throw new InvalidOperationException("SCR.Python: config.code обязателен");
        var ectx = ExpressionBridge.Context(ctx, ctx.Input.Items.FirstOrDefault());
        var stdin = ctx.Config.Get<string>("stdin") is { Length: > 0 } stdinTemplate
            ? Engine.Interpolate(stdinTemplate, ectx)
            : ctx.Input.Items.FirstOrDefault()?.Json.ToJsonString();
        var timeoutMs = Math.Clamp(ctx.Config.Get<int?>("timeoutMs") ?? 5_000, 200, 60_000);
        var url = (ctx.Config.Get<string>("url") ?? "http://localhost:8091").TrimEnd('/');

        using var client = ctx.Http.CreateClient("sandbox");
        using var response = await client.PostAsync(
            $"{url}/api/v1/python",
            new StringContent(new JsonObject
            {
                ["code"] = code,
                ["stdin"] = stdin,
                ["timeoutMs"] = timeoutMs,
            }.ToJsonString(), Encoding.UTF8, "application/json"), ct);
        response.EnsureSuccessStatusCode();
        var outcome = JsonNode.Parse(await response.Content.ReadAsStringAsync(ct))!.AsObject();

        if ((bool?)outcome["timedOut"] == true)
            throw new InvalidOperationException(
                $"SCR.Python: таймаут {timeoutMs} мс — процесс убит");

        var result = new JsonObject
        {
            ["exitCode"] = (int?)outcome["exitCode"],
            ["stdout"] = (string?)outcome["stdout"],
            ["stderr"] = (string?)outcome["stderr"],
        };
        var parsed = TryParseLastJsonLine((string?)outcome["stdout"]);
        if (parsed is not null)
            result["result"] = parsed;
        return new BlockResult(
            new Dictionary<string, List<Item>> { ["main"] = [new Item(result)] });
    }

    internal static JsonObject? TryParseLastJsonLine(string? stdout)
    {
        var lastLine = stdout?.Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .LastOrDefault()?.Trim();
        if (lastLine is null || lastLine.Length == 0 || lastLine[0] != '{')
            return null;
        try
        {
            return JsonNode.Parse(lastLine) is JsonObject parsed ? parsed : null;
        }
        catch
        {
            return null;
        }
    }
}

/// <summary>SCR-05 RunProcess (§4): внешний exe — аргументы, stdout/stderr,
/// exit code (через Sandbox-сервис с whitelist). timedOut — исключение.</summary>
[Block("SCR.RunProcess", "1.0.0", Category = "SCR", DisplayName = "RunProcess (внешний exe)")]
public sealed class RunProcessBlock : IBlock
{
    private static readonly ExpressionEngine Engine = new();
    public string TypeId => "SCR.RunProcess";
    public string Version => "1.0.0";

    public BlockSchema Schema => new(TypeId, Version, BlockSchemas.Parse("""
        {
          "type": "object",
          "properties": {
            "command": { "type": "string", "title": "Команда (выражение)" },
            "args": { "type": "array", "items": { "type": "string" },
                      "title": "Аргументы (каждый — выражение)" },
            "stdin": { "type": "string", "title": "Stdin (выражение)" },
            "timeoutMs": { "type": "integer", "default": 5000, "title": "Таймаут, мс" },
            "url": { "type": "string", "default": "http://localhost:8091", "title": "Sandbox-сервис" }
          },
          "required": ["command"]
        }
        """));

    public async Task<BlockResult> ExecuteAsync(BlockContext ctx, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var ectx = ExpressionBridge.Context(ctx, ctx.Input.Items.FirstOrDefault());
        var command = Engine.Interpolate(ctx.Config.Get<string>("command")
            ?? throw new InvalidOperationException("SCR.RunProcess: config.command обязателен"), ectx);
        var args = (ctx.Config.Get<JsonArray?>("args") ?? [])
            .Select(a => Engine.Interpolate(a?.ToString() ?? "", ectx)).ToList();
        var timeoutMs = Math.Clamp(ctx.Config.Get<int?>("timeoutMs") ?? 5_000, 200, 60_000);
        var url = (ctx.Config.Get<string>("url") ?? "http://localhost:8091").TrimEnd('/');

        using var client = ctx.Http.CreateClient("sandbox");
        using var response = await client.PostAsync(
            $"{url}/api/v1/process",
            new StringContent(new JsonObject
            {
                ["command"] = command,
                ["args"] = new JsonArray([.. args.Select(a => (JsonNode?)a)]),
                ["stdin"] = ctx.Config.Get<string>("stdin") is { Length: > 0 } stdinTemplate
                    ? Engine.Interpolate(stdinTemplate, ectx)
                    : null,
                ["timeoutMs"] = timeoutMs,
            }.ToJsonString(), Encoding.UTF8, "application/json"), ct);
        response.EnsureSuccessStatusCode();
        var outcome = JsonNode.Parse(await response.Content.ReadAsStringAsync(ct))!.AsObject();

        if ((bool?)outcome["timedOut"] == true)
            throw new InvalidOperationException(
                $"SCR.RunProcess: таймаут {timeoutMs} мс — процесс убит");

        return new BlockResult(new Dictionary<string, List<Item>> { ["main"] =
        [
            new Item(new JsonObject
            {
                ["command"] = command,
                ["exitCode"] = (int?)outcome["exitCode"],
                ["stdout"] = (string?)outcome["stdout"],
                ["stderr"] = (string?)outcome["stderr"],
            }),
        ]});
    }
}
