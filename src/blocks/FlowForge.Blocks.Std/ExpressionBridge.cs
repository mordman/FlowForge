using System.Text.Json.Nodes;
using FlowForge.Expressions;

namespace FlowForge.Blocks.Std;

/// <summary>Мост BlockContext → ExpressionContext: $json/$item/$items/$vars/$params/$('Узел')/$now/
/// $execution/$workflow (§2). NodeOutputs и Params заполняет движок графа; секреты — $secrets.ref.
/// B2 (аудит 2026-12-29): $secrets.ref('name') подключён к CredentialHub через ctx.Credentials —
/// name — id креда (или полный ref «cred://id»); значением считается поле «value», при его
/// отсутствии — единственное поле креда (несколько полей — блок SEC.GetSecret §4.17).</summary>
internal static class ExpressionBridge
{
    public static ExpressionContext Context(BlockContext ctx, Item? item = null, int index = 0) => new()
    {
        Json = item?.Json,
        ItemIndex = index,
        Items = [.. ctx.Input.Items.Select(i => i.Json)],
        NodeOutputs = ctx.EffectiveNodeOutputs,
        Params = ctx.EffectiveParams,
        Vars = ctx.Vars.Snapshot().ToDictionary(kv => kv.Key, kv => kv.Value.Value),
        Now = DateTimeOffset.UtcNow,
        RunId = ctx.RunId,
        WorkflowId = ctx.WorkflowId,
        NodeId = ctx.BlockId,
        NodeName = ctx.BlockId,
        SecretResolver = ctx.Credentials is null ? null : name => ResolveSecret(ctx.Credentials, name),
    };

    private static string ResolveSecret(ICredentialResolver credentials, string name)
    {
        // Jint-выражения синхронны; движок исполняется в потоке узла без SynchronizationContext
        var reference = name.StartsWith("cred://", StringComparison.Ordinal) ? name : $"cred://{name}";
        var resolved = credentials.ResolveAsync(reference, CancellationToken.None).GetAwaiter().GetResult();
        if (resolved.Fields.TryGetValue("value", out var value))
            return value;
        if (resolved.Fields.Count == 1)
            return resolved.Fields.Values.First();
        throw new InvalidOperationException(
            $"$secrets.ref('{name}'): у креда нет поля «value» и полей несколько ({string.Join(", ", resolved.Fields.Keys)}) — укажите поле блоком SEC.GetSecret (§4.17)");
    }
}
