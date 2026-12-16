using System.Text.Json.Nodes;

namespace FlowForge.Blocks.Std;

/// <summary>AUZ-01/02/03 (§13): решение RBAC вычисляется ДО бизнес-логики через IPermissionEvaluator.</summary>
public static class AuthzSupport
{
    public static async Task<BlockResult> CheckAsync(
        IPermissionEvaluator permissions, BlockContext ctx, string kind,
        string? configured, CancellationToken ct)
    {
        var decision = await permissions.EvaluateAsync(ctx, ct);
        var target = configured ?? "";
        return new BlockResult(new Dictionary<string, List<Item>>
        {
            ["main"] = decision.Allowed
                ? [.. ctx.Input.Items.Select(i => i.WithJson(j =>
                {
                    j["allowed"] = true;
                    j[kind] = target;
                    return j;
            }))]
                : [],
            ["denied"] = decision.Allowed
                ? []
                :
                [
                    new Item(new JsonObject
                    {
                        ["allowed"] = false,
                        [kind] = target,
                        ["deniedBy"] = decision.DeniedBy,
                        ["reason"] = decision.Reason,
                    }),
                ],
        });
    }
}

[Block("AUZ.CheckPermission", "1.0.0", Category = "AUZ", DisplayName = "CheckPermission (RBAC)")]
public sealed class CheckPermissionBlock(IPermissionEvaluator permissions) : IBlock
{
    public string TypeId => "AUZ.CheckPermission";
    public string Version => "1.0.0";
    public BlockSchema Schema => new(TypeId, Version, BlockSchemas.Parse("""
        { "type": "object", "properties": {
            "resource": { "type": "string", "title": "Ресурс (напр. workflow:wf-1)" },
            "action": { "type": "string", "title": "Действие (run|read|write|…)" } },
          "required": ["resource", "action"] }
        """));

    public Task<BlockResult> ExecuteAsync(BlockContext ctx, CancellationToken ct)
        => AuthzSupport.CheckAsync(permissions, ctx, "permission",
            ctx.Config.Get<string>("resource") + ":" + ctx.Config.Get<string>("action"), ct);
}

[Block("AUZ.CheckRole", "1.0.0", Category = "AUZ", DisplayName = "CheckRole (роль)")]
public sealed class CheckRoleBlock(IPermissionEvaluator permissions) : IBlock
{
    public string TypeId => "AUZ.CheckRole";
    public string Version => "1.0.0";
    public BlockSchema Schema => new(TypeId, Version, BlockSchemas.Parse("""
        { "type": "object", "properties": { "role": { "type": "string" } }, "required": ["role"] }
        """));

    public Task<BlockResult> ExecuteAsync(BlockContext ctx, CancellationToken ct)
        => AuthzSupport.CheckAsync(permissions, ctx, "role", ctx.Config.Get<string>("role"), ct);
}

[Block("AUZ.CheckPolicy", "1.0.0", Category = "AUZ", DisplayName = "CheckPolicy (политика)")]
public sealed class CheckPolicyBlock(IPermissionEvaluator permissions) : IBlock
{
    public string TypeId => "AUZ.CheckPolicy";
    public string Version => "1.0.0";
    public BlockSchema Schema => new(TypeId, Version, BlockSchemas.Parse("""
        { "type": "object", "properties": { "policy": { "type": "string" } }, "required": ["policy"] }
        """));

    public Task<BlockResult> ExecuteAsync(BlockContext ctx, CancellationToken ct)
        => AuthzSupport.CheckAsync(permissions, ctx, "policy", ctx.Config.Get<string>("policy"), ct);
}
