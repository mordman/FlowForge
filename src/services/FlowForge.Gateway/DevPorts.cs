using System.Data.Common;
using FlowForge.Blocks;
using Microsoft.Data.Sqlite;
using Npgsql;

namespace FlowForge.Gateway;

/// <summary>B6 (аудит 2026-12-29): реальные dev-порты хоста. Раньше Gateway регистрировал
/// ThrowingDbFactory/ThrowingHttpFactory — DB.*/NET.*/LLM.*/SND.*-блоки бросали «недоступны в M1»
/// в единственном реальном хосте. Теперь: IDbProviderFactory — ADO-провайдеры, подключённые
/// пакетами платформы (SQLite — Microsoft.Data.Sqlite, PostgreSQL — Npgsql; mysql/mssql/oracle —
/// подключите пакет у хоста, ошибка явная), IHttpClientFactory — пул System.Net.Http.</summary>
public sealed class AdoDbProviderFactory : IDbProviderFactory
{
    public DbConnection Create(string provider, string connectionString)
        => (provider ?? "").Trim().ToLowerInvariant() switch
        {
            "sqlite" => new SqliteConnection(connectionString),
            "postgres" or "postgresql" or "npgsql" => new NpgsqlConnection(connectionString),
            _ => throw new NotSupportedException(
                $"DB-провайдер «{provider}» не подключён в этом хосте (доступны: sqlite, postgres; для mysql/mssql/oracle подключите ADO-пакет)"),
        };
}

/// <summary>B6: HTTP-фабрика NET-блоков поверх System.Net.Http.IHttpClientFactory —
/// пул соединений и общий таймаут хоста (раньше — ThrowingHttpFactory, до него — new HttpClient()).</summary>
public sealed class PooledHttpClientFactory(System.Net.Http.IHttpClientFactory factory) : FlowForge.Blocks.IHttpClientFactory
{
    public HttpClient CreateClient(string name)
        => factory.CreateClient(string.IsNullOrWhiteSpace(name) ? "flowforge-blocks" : name);
}
