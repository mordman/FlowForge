namespace FlowForge.Domain;

// Строго типизированные идентификаторы (StrongTypedId) — исключают перепутывание ключей;
// через границы сервисов проходят в строковом виде (message headers, §9 промпта).
public readonly record struct TenantId(string Value)
{
    public override string ToString() => Value;
}

public readonly record struct WorkflowId(string Value)
{
    public override string ToString() => Value;
}

public readonly record struct RunId(string Value)
{
    public override string ToString() => Value;
}

public readonly record struct BlockId(string Value)
{
    public override string ToString() => Value;
}

public readonly record struct ItemId(string Value)
{
    public override string ToString() => Value;
}

public readonly record struct BatchId(string Value)
{
    public override string ToString() => Value;
}
