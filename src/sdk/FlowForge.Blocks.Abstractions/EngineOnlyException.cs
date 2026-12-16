namespace FlowForge.Blocks;

/// <summary>
/// Контейнерные блоки (§5.1) — SubWorkflow, TryCatchFinally, Retry — исполняются движком графа:
/// прямое исполнение блока без движка запрещено. Движок перехватывает эти TypeId до конвейера.
/// </summary>
public sealed class EngineOnlyException(string message) : InvalidOperationException(message);
