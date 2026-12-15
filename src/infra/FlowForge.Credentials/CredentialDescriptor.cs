namespace FlowForge.Credentials;

/// <summary>Публичное описание креда: БЕЗ значений полей (write-only §7 — секреты не читаются обратно).</summary>
public sealed record CredentialDescriptor(string Id, string Kind, DateTimeOffset UpdatedAt);
