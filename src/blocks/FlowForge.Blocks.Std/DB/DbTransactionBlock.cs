using FlowForge.Blocks;

namespace FlowForge.Blocks.Std;

/// <summary>DB-05 DbTransaction: транзакционный регион (§4.1) — тело = нисходящий
/// регион до Join/контейнера; SQL-блоки внутри наследуют соединение и транзакцию
/// (ambient, ключ provider+credential); commit при успехе региона, rollback при падении.
/// Исполняется движком графа.</summary>
[Block("DB.DbTransaction", "1.0.0", Category = "DB", DisplayName = "DbTransaction (регион)")]
public sealed class DbTransactionBlock : IBlock
{
    public string TypeId => "DB.DbTransaction";
    public string Version => "1.0.0";

    public BlockSchema Schema => new(TypeId, Version, BlockSchemas.Parse("""
        {
          "type": "object",
          "properties": {
            "provider": { "type": "string", "title": "Провайдер БД" },
            "credential": { "type": "string", "title": "cred:// (connectionString)" },
            "isolationLevel": {
              "type": "string",
              "enum": ["readUncommitted", "readCommitted", "repeatableRead", "serializable", "snapshot"],
              "default": "readCommitted",
              "title": "Уровень изоляции"
            }
          },
          "required": ["provider", "credential"]
        }
        """));

    public Task<BlockResult> ExecuteAsync(BlockContext ctx, CancellationToken ct)
        => throw new EngineOnlyException(
            "DB.DbTransaction исполняется движком графа (§4.1): регион + commit/rollback — RunExecutor");
}
