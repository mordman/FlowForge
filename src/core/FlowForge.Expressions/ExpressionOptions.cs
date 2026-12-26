namespace FlowForge.Expressions;

/// <summary>Лимиты песочницы выражений (§2): CPU 100 мс, память 16 МБ, результат 1 МБ.</summary>
public sealed record ExpressionOptions
{
    public int CpuTimeoutMs { get; init; } = 100;
    public uint MemoryLimitBytes { get; init; } = 16 * 1024 * 1024;
    public int MaxStatements { get; init; } = 10_000;
    public int MaxResultBytes { get; init; } = 1024 * 1024;
    public int MaxInterpolations { get; init; } = 64;
    // без лимита глубокая рекурсия валит процесс stack overflow'ом до срабатывания MaxStatements
    public int MaxRecursionDepth { get; init; } = 256;

    public static ExpressionOptions Default { get; } = new();
}
