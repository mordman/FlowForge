using System.Data.Common;
using FlowForge.Blocks;

namespace FlowForge.Gateway;

/// <summary>Dev-порты хоста M1: IDbProviderFactory/IHttpClientFactory — заглушки
/// (DB/NET-блоки подключаются в M2); креды идут через DbCredentialHub.</summary>
public sealed class ThrowingDbFactory : IDbProviderFactory
{
    public DbConnection Create(string provider, string connectionString)
        => throw new InvalidOperationException("DB-блоки недоступны в M1 (подключаются в M2)");
}

public sealed class ThrowingHttpFactory : FlowForge.Blocks.IHttpClientFactory
{
    public HttpClient CreateClient(string name)
        => throw new InvalidOperationException("NET-блоки недоступны в M1 (подключаются в M2)");
}
