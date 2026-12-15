namespace FlowForge.Blocks;

/// <summary>Контракт блока FlowForge (§5.1 ТЗ). В блоке — только бизнес-логика:
/// сквозная функциональность добавляется конвейером middleware (§12).</summary>
public interface IBlock
{
    /// <summary>Тип блока в реестре, напр. "FS.ReadFile" или "CUSTOM.InnValidator".</summary>
    string TypeId { get; }

    /// <summary>Semver блока; версии пиннятся в DSL.</summary>
    string Version { get; }

    /// <summary>JSON Schema параметров блока (форма генерируется автоматически).</summary>
    BlockSchema Schema { get; }

    /// <summary>Исполнение блока. Бросание исключения = failure (обрабатывают политики §12).</summary>
    Task<BlockResult> ExecuteAsync(BlockContext ctx, CancellationToken ct);
}

/// <summary>Атрибут регистрации блока: TypeId, Version, категория, отображаемое имя.</summary>
[AttributeUsage(AttributeTargets.Class)]
public sealed class BlockAttribute(string typeId, string version) : Attribute
{
    public string TypeId { get; } = typeId;
    public string Version { get; } = version;
    public string? Category { get; set; }
    public string? DisplayName { get; set; }
}
