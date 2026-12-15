namespace FlowForge.Blocks;

/// <summary>
/// §12-5 Validation — JSON Schema входов/конфига блока до бизнес-логики.
/// Схема берётся из реестра блока (M1: JsonSchema.Net в реализации порта).
/// </summary>
public sealed class ValidationMiddleware(IBlockInputValidator validator) : IBlockMiddleware
{
    public async Task<BlockResult> InvokeAsync(BlockContext ctx, BlockDelegate next, CancellationToken ct)
    {
        var outcome = await validator.ValidateAsync(ctx, ct);
        if (!outcome.Valid)
            throw new BlockValidationException(outcome.Errors);

        return await next(ctx, ct);
    }
}
