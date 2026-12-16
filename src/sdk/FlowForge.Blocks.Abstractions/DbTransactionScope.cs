using System.Data.Common;

namespace FlowForge.Blocks;

/// <summary>Ambient-транзакции (§4.1): регион DB.DbTransaction открывает соединение
/// и транзакцию, SQL-блоки внутри региона наследуют их по ключу (provider, credential).
/// AsyncLocal — как System.Transactions: течёт по await-цепочкам, параллельные ветви
/// региона наследуют транзакцию запуска.</summary>
public static class AmbientDbTransactions
{
    /// <summary>Открытая транзакция региона: connection владеет DbTransaction-блок.</summary>
    public sealed record Enlistment(DbConnection Connection, DbTransaction Transaction);

    private static readonly AsyncLocal<Dictionary<string, Enlistment>> Ambient = new();

    public static string Key(string provider, string credentialRef)
        => provider + "\n" + credentialRef;

    /// <summary>Зарегистрировать транзакцию региона; dispose — снять (без commit/rollback).</summary>
    public static IDisposable Begin(
        string provider, string credentialRef, DbConnection connection, DbTransaction transaction)
    {
        var key = Key(provider, credentialRef);
        var scope = Ambient.Value ?? [];
        var previous = scope.TryGetValue(key, out var old) ? old : null;
        scope[key] = new Enlistment(connection, transaction);
        Ambient.Value = scope;
        return new Reverter(key, previous);
    }

    public static bool TryGet(
        string provider, string credentialRef,
        out DbConnection connection, out DbTransaction transaction)
    {
        connection = null!;
        transaction = null!;
        if (Ambient.Value is not { } scope)
            return false;
        if (!scope.TryGetValue(Key(provider, credentialRef), out var enlistment))
            return false;
        connection = enlistment.Connection;
        transaction = enlistment.Transaction;
        return true;
    }

    private sealed class Reverter(string key, Enlistment? previous) : IDisposable
    {
        public void Dispose()
        {
            if (Ambient.Value is { } scope)
            {
                if (previous is null)
                    scope.Remove(key);
                else
                    scope[key] = previous;
            }
        }
    }
}
