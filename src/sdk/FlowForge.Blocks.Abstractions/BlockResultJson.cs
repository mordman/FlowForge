using System.Text.Json.Nodes;

namespace FlowForge.Blocks;

/// <summary>
/// B4-полный (аудит 2026-12-29): сериализация BlockResult в журнал эффектов/идемпотентности
/// (§9, §12-9). Формат совместим с прежней сериализацией идемпотентности (Persistence):
/// { "ports": { "main": [ { "json": …, "binaryRefs": […], "lineage": […] } ] },
///   "outcome", "externalId", "errorCode" } — единая точка для DbEffectJournal (outbox-payload
/// при завершении узла) и DbIdempotencyStore.
/// </summary>
public static class BlockResultJson
{
    public static string Serialize(BlockResult result)
    {
        var ports = new JsonObject();
        foreach (var (port, items) in result.EffectivePorts)
            ports[port] = new JsonArray([.. items.Select(item => new JsonObject
            {
                ["json"] = item.Json.DeepClone(),
                ["binaryRefs"] = new JsonArray([.. item.BinaryRefs.Select(r => JsonValue.Create(r))]),
                ["lineage"] = new JsonArray([.. item.Lineage.Select(l => new JsonObject
                {
                    ["blockId"] = l.BlockId, ["port"] = l.Port,
                })]),
            })]);

        return new JsonObject
        {
            ["ports"] = ports,
            ["outcome"] = result.Outcome.ToString(),
            ["externalId"] = result.ExternalId,
            ["errorCode"] = result.ErrorCode,
        }.ToJsonString();
    }

    public static BlockResult Deserialize(string json)
    {
        var root = JsonNode.Parse(json)!.AsObject();
        var ports = new Dictionary<string, List<Item>>(StringComparer.Ordinal);
        foreach (var (port, items) in root["ports"]?.AsObject() ?? [])
        {
            var list = new List<Item>();
            foreach (var raw in items?.AsArray() ?? [])
            {
                var obj = raw?.AsObject();
                IReadOnlyList<string> refs = obj?["binaryRefs"] is { } r
                    ? [.. r.AsArray().Select(x => (string)x!)]
                    : [];
                IReadOnlyList<LineageEntry> lineage = obj?["lineage"] is { } lin
                    ? [.. lin.AsArray().Select(x => new LineageEntry(
                        (string)x!.AsObject()["blockId"]!, (string)x.AsObject()["port"]!))]
                    : [];
                list.Add(obj?["json"] is { } itemJson
                    ? new Item(itemJson.DeepClone().AsObject()) { BinaryRefs = refs, Lineage = lineage }
                    : new Item([]) { BinaryRefs = refs, Lineage = lineage });
            }
            ports[port] = list;
        }

        return new BlockResult(
            ports,
            root["outcome"] is { } outcome
                ? Enum.Parse<BlockOutcome>(outcome.GetValue<string>())
                : BlockOutcome.Ok,
            (string?)root["externalId"],
            (string?)root["errorCode"]);
    }

    /// <summary>Порты результата как их хранит NodeRunState.Outputs (порт → items' json) —
    /// для восстановления выходов узла из outbox-записи журнала при reconcile.</summary>
    public static Dictionary<string, List<JsonObject>> DeserializePorts(string json)
    {
        var result = Deserialize(json);
        var ports = new Dictionary<string, List<JsonObject>>(StringComparer.Ordinal);
        foreach (var (port, items) in result.EffectivePorts)
            ports[port] = [.. items.Select(i => i.Json.DeepClone().AsObject())];
        return ports;
    }
}
