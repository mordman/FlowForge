namespace FlowForge.Blocks;

/// <summary>Исключения конвейера §12: различаются для аудита (§12-3) и onError-семантики (§1.4).</summary>

/// <summary>Отказ в правах (PermissionMiddleware) — аудируется как denial.</summary>
public sealed class BlockPermissionDeniedException(string message, string? deniedBy = null)
    : Exception(message)
{
    public string? DeniedBy { get; } = deniedBy;
}

/// <summary>Невалидные входы/конфиг (ValidationMiddleware).</summary>
public sealed class BlockValidationException(IReadOnlyList<string> errors)
    : Exception($"Block input validation failed: {string.Join("; ", errors)}")
{
    public IReadOnlyList<string> Errors { get; } = errors;
}

/// <summary>Таймаут блока (TimeoutMiddleware, linked CTS).</summary>
public sealed class BlockTimeoutException(int timeoutMs)
    : Exception($"Block exceeded timeout of {timeoutMs} ms")
{
    public int TimeoutMs { get; } = timeoutMs;
}

/// <summary>Блок упал после исчерпания политик (ResilienceMiddleware) — идёт в onError-логику Run.</summary>
public sealed class BlockExecutionException(string blockType, int attempts, Exception inner)
    : Exception($"Block {blockType} failed after {attempts} attempts.", inner)
{
    public string BlockType { get; } = blockType;
    public int Attempts { get; } = attempts;
}
