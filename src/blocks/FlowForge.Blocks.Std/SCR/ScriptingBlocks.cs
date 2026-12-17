using System.Text;
using System.Text.Json.Nodes;
using FlowForge.Expressions;
using Microsoft.CodeAnalysis.CSharp.Scripting;
using Microsoft.CodeAnalysis.Scripting;

namespace FlowForge.Blocks.Std;

/// <summary>SCR-01 CSharpScript: Roslyn-скрипт (§4.15). Глобалы: Globals
/// ({ json, vars, params }) и return-значение; таймаут — политиками блока
/// (§1.4 timeoutMs). Исполнение в процессе платформы: полная изоляция процесса —
/// Sandbox-режим M5+ (задокументировано). Границы в процессе: платформенные
/// порты (Db/Binary/Credentials/Http) недоступны — скрипту видны только данные
/// контекста (Globals: Json/Vars/Params/Index); Roslyn резолвит транзитивные
/// зависимости подключённых сборок, поэтому файловые/сетевые вызовы ограничиваются
/// на уровне эксплуатации (доверенные авторы, RBAC Designer §13).</summary>
[Block("SCR.CSharpScript", "1.0.0", Category = "SCR", DisplayName = "CSharpScript (Roslyn)")]
public sealed class CSharpScriptBlock : IBlock
{
    private static readonly ExpressionEngine Engine = new();
    public string TypeId => "SCR.CSharpScript";
    public string Version => "1.0.0";

    public BlockSchema Schema => new(TypeId, Version, BlockSchemas.Parse("""
        {
          "type": "object",
          "properties": {
            "script": { "type": "string", "title": "Код C# (return …; Globals.json/vars)" },
            "targetField": { "type": "string", "default": "scriptResult" }
          },
          "required": ["script"]
        }
        """));

    public async Task<BlockResult> ExecuteAsync(BlockContext ctx, CancellationToken ct)
    {
        var script = ctx.Config.Get<string>("script")
            ?? throw new InvalidOperationException("SCR.CSharpScript: config.script обязателен");
        var targetField = ctx.Config.Get<string>("targetField") ?? "scriptResult";

        var items = new List<Item>();
        for (var i = 0; i < ctx.Input.Items.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            var item = ctx.Input.Items[i];
            var ectx = ExpressionBridge.Context(ctx, item, i);
            var globals = new ScriptGlobals
            {
                Json = item.Json.DeepClone().AsObject(),
                Vars = ctx.Vars.Snapshot().ToDictionary(kv => kv.Key, kv => kv.Value.Value),
                Params = ctx.EffectiveParams.ToDictionary(kv => kv.Key, kv => kv.Value),
                Index = i,
            };
            var options = ScriptOptions.Default
                .WithImports("System", "System.Linq", "System.Collections.Generic", "System.Text.Json")
                .WithReferences(
                    typeof(Enumerable).Assembly,          // System.Linq
                    typeof(System.Text.Json.Nodes.JsonObject).Assembly)
                .WithAllowUnsafe(false);
            var result = await CSharpScript.EvaluateAsync(script, options, globals, typeof(ScriptGlobals), ct);

            var json = item.Json.DeepClone().AsObject();
            json[targetField] = result switch
            {
                null => null,
                JsonNode node => node.DeepClone(),
                string text => text,
                IConvertible convertible => Convert.ToString(convertible, System.Globalization.CultureInfo.InvariantCulture),
                _ => System.Text.Json.JsonSerializer.SerializeToNode(result),
            };
            items.Add(new Item(json));
        }
        return new BlockResult(new Dictionary<string, List<Item>> { ["main"] = items });
    }

    /// <summary>Глобалы скрипта: только данные контекста, никаких портов платформы.</summary>
    public sealed class ScriptGlobals
    {
        public JsonObject? Json { get; init; }
        public IReadOnlyDictionary<string, object?> Vars { get; init; } = new Dictionary<string, object?>();
        public IReadOnlyDictionary<string, object?> Params { get; init; } = new Dictionary<string, object?>();
        public int Index { get; init; }
    }
}

/// <summary>SCR-04 PowerShell: скрипт/командлет (§4.15) — исполнение через
/// Sandbox-сервис (процесс pwsh -Command, изоляция §7); тесты — fake-HTTP
/// (как SCR.RunProcess). pwsh должен быть в образе Sandbox.</summary>
[Block("SCR.PowerShell", "1.0.0", Category = "SCR", DisplayName = "PowerShell (pwsh)")]
public sealed class PowerShellBlock : IBlock
{
    private static readonly ExpressionEngine Engine = new();
    public string TypeId => "SCR.PowerShell";
    public string Version => "1.0.0";

    public BlockSchema Schema => new(TypeId, Version, BlockSchemas.Parse("""
        {
          "type": "object",
          "properties": {
            "script": { "type": "string", "title": "Скрипт (выражение)" },
            "timeoutMs": { "type": "integer", "default": 10000, "minimum": 200, "maximum": 60000 },
            "url": { "type": "string", "default": "http://localhost:8091", "title": "Sandbox-сервис" }
          },
          "required": ["script"]
        }
        """));

    public async Task<BlockResult> ExecuteAsync(BlockContext ctx, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var ectx = ExpressionBridge.Context(ctx, ctx.Input.Items.FirstOrDefault());
        var script = Engine.Interpolate(ctx.Config.Get<string>("script")
            ?? throw new InvalidOperationException("SCR.PowerShell: config.script обязателен"), ectx);
        var timeoutMs = Math.Clamp(ctx.Config.Get<int?>("timeoutMs") ?? 10_000, 200, 60_000);
        var url = (ctx.Config.Get<string>("url") ?? "http://localhost:8091").TrimEnd('/');

        using var client = ctx.Http.CreateClient("sandbox");
        using var response = await client.PostAsync(
            $"{url}/api/v1/process",
            new StringContent(new JsonObject
            {
                ["command"] = "pwsh",
                ["args"] = new JsonArray("-NoProfile", "-NonInteractive", "-Command", script),
                ["stdin"] = null,
                ["timeoutMs"] = timeoutMs,
            }.ToJsonString(), Encoding.UTF8, "application/json"), ct);
        response.EnsureSuccessStatusCode();
        var outcome = JsonNode.Parse(await response.Content.ReadAsStringAsync(ct))!.AsObject();

        if ((bool?)outcome["timedOut"] == true)
            throw new InvalidOperationException($"SCR.PowerShell: таймаут {timeoutMs} мс — процесс убит");

        var exitCode = (int?)outcome["exitCode"] ?? -1;
        if (exitCode != 0)
            throw new InvalidOperationException(
                $"SCR.PowerShell: pwsh завершился с кодом {exitCode}: {outcome["stderr"]}");

        return new BlockResult(new Dictionary<string, List<Item>> { ["main"] =
        [
            new Item(new JsonObject
            {
                ["stdout"] = (string?)outcome["stdout"],
                ["exitCode"] = exitCode,
            }),
        ]});
    }
}
