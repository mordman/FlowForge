using System.Text.Json.Nodes;

namespace FlowForge.Blocks.Std;

/// <summary>FLW-17 Merge: append / byPosition / byKey / chooseBranch (§1.5).
/// Ветви помечаются полем branchField (по умолчанию __branch) — его ставит движок графа (M1.3).</summary>
[Block("FLW.Merge", "1.0.0", Category = "FLW", DisplayName = "Merge (слияние ветвей)")]
public sealed class MergeBlock : IBlock
{
    public string TypeId => "FLW.Merge";
    public string Version => "1.0.0";

    public BlockSchema Schema => new(TypeId, Version, BlockSchemas.Parse("""
        {
          "type": "object",
          "properties": {
            "mode": { "type": "string", "enum": ["append", "byPosition", "byKey", "chooseBranch"], "default": "append" },
            "branchField": { "type": "string", "default": "__branch" },
            "key": { "type": "string", "title": "Путь ключа (byKey)" },
            "joinMode": { "type": "string", "enum": ["inner", "left"], "default": "inner" },
            "primary": { "type": "string", "title": "Ведущая ветвь (byKey)" },
            "branch": { "type": "string", "title": "Ветвь (chooseBranch); пусто = первая непустая" },
            "missingPolicy": { "type": "string", "enum": ["null", "skip"], "default": "null" }
          }
        }
        """));

    public Task<BlockResult> ExecuteAsync(BlockContext ctx, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var mode = ctx.Config.Get<string>("mode") ?? "append";
        var branchField = ctx.Config.Get<string>("branchField") ?? "__branch";
        var items = ctx.Input.Items;

        List<Item> merged = mode switch
        {
            "byPosition" => MergeByPosition(ctx, items, branchField),
            "byKey" => MergeByKey(ctx, items, branchField),
            "chooseBranch" => MergeChooseBranch(ctx, items, branchField),
            _ => [.. items],
        };

        return Task.FromResult(new BlockResult(new Dictionary<string, List<Item>> { ["main"] = merged }));
    }

    private static List<Item> MergeByPosition(
        BlockContext ctx, IReadOnlyList<Item> items, string branchField)
    {
        var byBranch = GroupByBranch(items, branchField);
        if (byBranch.Count == 0) return [];

        var missingPolicy = ctx.Config.Get<string>("missingPolicy") ?? "null";
        var maxLength = byBranch.Values.Max(list => list.Count);
        var result = new List<Item>();

        for (var index = 0; index < maxLength; index++)
        {
            var combined = new JsonObject();
            foreach (var (branch, branchItems) in byBranch)
            {
                if (index < branchItems.Count)
                    MergeInto(combined, branchItems[index].Json);
                else if (missingPolicy != "skip")
                    combined[branch + "Missing"] = null;
            }
            result.Add(new Item(combined));
        }

        return result;
    }

    private static List<Item> MergeByKey(
        BlockContext ctx, IReadOnlyList<Item> items, string branchField)
    {
        var keyPath = ctx.Config.Get<string>("key")
            ?? throw new InvalidOperationException("FLW.Merge byKey: config.key обязателен");
        var joinMode = ctx.Config.Get<string>("joinMode") ?? "inner";

        var byBranch = GroupByBranch(items, branchField);
        if (byBranch.Count == 0) return [];

        var primaryName = ctx.Config.Get<string>("primary") ?? byBranch.Keys.First();
        if (!byBranch.TryGetValue(primaryName, out var primary))
            primary = byBranch.Values.First();
        var others = byBranch.Where(kv => kv.Key != primaryName).Select(kv => kv.Value).ToList();

        var result = new List<Item>();
        foreach (var item in primary)
        {
            var keyValue = JsonPaths.Get(item.Json, keyPath)?.ToJsonString();
            var combined = item.Json.DeepClone().AsObject();
            var allMatched = true;

            foreach (var other in others)
            {
                var match = other.FirstOrDefault(o =>
                    JsonPaths.Get(o.Json, keyPath)?.ToJsonString() == keyValue);
                if (match is not null)
                    MergeInto(combined, match.Json);
                else
                    allMatched = false;
            }

            if (joinMode == "inner" && !allMatched) continue;
            result.Add(new Item(combined));
        }

        return result;
    }

    private static List<Item> MergeChooseBranch(
        BlockContext ctx, IReadOnlyList<Item> items, string branchField)
    {
        var byBranch = GroupByBranch(items, branchField);
        if (byBranch.Count == 0) return [];

        if (ctx.Config.Get<string>("branch") is { } branch && byBranch.ContainsKey(branch))
            return [.. byBranch[branch]];

        var firstNonEmpty = byBranch.Values.FirstOrDefault(list => list.Count > 0);
        return firstNonEmpty is null ? [] : [.. firstNonEmpty];
    }

    private static Dictionary<string, List<Item>> GroupByBranch(IReadOnlyList<Item> items, string branchField)
    {
        var byBranch = new Dictionary<string, List<Item>>();
        foreach (var item in items)
        {
            var branch = item.Json[branchField]?.ToString() ?? "default";
            if (!byBranch.TryGetValue(branch, out var list))
                byBranch[branch] = list = [];
            list.Add(item);
        }
        return byBranch;
    }

    private static void MergeInto(JsonObject target, JsonObject source)
    {
        foreach (var (key, value) in source)
            if (!target.ContainsKey(key))
                target[key] = value?.DeepClone();
    }
}
