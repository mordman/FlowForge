using System.Security.Cryptography;
using System.Text.Json.Nodes;
using FlowForge.Blocks;
using FlowForge.Credentials;
using FlowForge.GraphEngine;
using Microsoft.EntityFrameworkCore;

namespace FlowForge.Persistence;

/// <summary>Durable-хранилище Run поверх EF (§9): PG в проде, SQLite в тестах; per-tenant.</summary>
public sealed class DbRunStore(DbContextOptions<FlowForgeDbContext> options) : IRunStore
{
    public async Task SaveAsync(RunState state, CancellationToken ct = default)
    {
        await using var db = new FlowForgeDbContext(options);
        await RunStateMapper.SaveAsync(db, state, ct);
    }

    public async Task<RunState?> GetAsync(string runId, CancellationToken ct = default)
    {
        await using var db = new FlowForgeDbContext(options);
        return await RunStateMapper.LoadAsync(db, runId, ct);
    }

    public async Task<IReadOnlyList<RunState>> ListAsync(string? workflowId = null, CancellationToken ct = default)
    {
        await using var db = new FlowForgeDbContext(options);
        var query = db.Runs.AsNoTracking();
        if (workflowId is not null)
            query = query.Where(r => r.WorkflowId == workflowId);
        var runs = await query.OrderBy(r => r.StartedAt).ToListAsync(ct);
        var result = new List<RunState>();
        foreach (var run in runs)
        {
            var state = await RunStateMapper.LoadAsync(db, run.Id, ct);
            if (state is not null)
                result.Add(state);
        }

        return result;
    }

    /// <summary>Follow-up B (M3): страница запусков одним SQL-запросом (+ счётчики узлов GROUP BY) —
    /// вместо ListAsync: полная выборка + RunStateMapper.LoadAsync на каждый run (N+1 тяжёлых загрузок).</summary>
    public async Task<RunPage> PageAsync(int skip, int take, string? workflowId = null, RunStatus? status = null,
        string? tenantId = null, string? userId = null, CancellationToken ct = default)
    {
        await using var db = new FlowForgeDbContext(options);
        var query = db.Runs.AsNoTracking();
        if (workflowId is not null)
            query = query.Where(r => r.WorkflowId == workflowId);
        if (status is not null)
            query = query.Where(r => r.Status == status.ToString());   // Status — строка в RunEntity
        if (tenantId is not null)
            query = query.Where(r => r.TenantId == tenantId);
        if (userId is not null)
            query = query.Where(r => r.UserId == userId);

        var total = await query.CountAsync(ct);
        var page = await query.OrderByDescending(r => r.StartedAt)
            .Skip(Math.Max(0, skip)).Take(Math.Max(0, take))
            .ToListAsync(ct);

        var ids = page.Select(r => r.Id).ToList();
        var counts = new Dictionary<string, (int NodesTotal, int NodesSucceeded, int NodesFailed)>(StringComparer.Ordinal);
        if (ids.Count > 0)
        {
            var grouped = await db.BlockResults.AsNoTracking()
                .Where(b => ids.Contains(b.RunId))
                .GroupBy(b => b.RunId)
                .Select(g => new
                {
                    RunId = g.Key,
                    NodesTotal = g.Count(),
                    NodesSucceeded = g.Count(x => x.Status == "Succeeded"),
                    NodesFailed = g.Count(x => x.Status == "Failed"),
                })
                .ToListAsync(ct);
            foreach (var row in grouped)
                counts[row.RunId] = (row.NodesTotal, row.NodesSucceeded, row.NodesFailed);
        }

        List<RunRow> items = [.. page.Select(r =>
        {
            var (nodesTotal, nodesSucceeded, nodesFailed) =
                counts.TryGetValue(r.Id, out var c) ? c : (0, 0, 0);
            return new RunRow(
                r.Id, r.WorkflowId, r.WorkflowName, r.TenantId, r.UserId,
                Enum.Parse<RunStatus>(r.Status),
                new DateTimeOffset(r.StartedAt, TimeSpan.Zero),
                r.FinishedAt is { } f ? new DateTimeOffset(f, TimeSpan.Zero) : null,
                r.Error, nodesTotal, nodesSucceeded, nodesFailed);
        })];
        return new RunPage(total, items);
    }
}

/// <summary>Сценарии + версии (§14): latest по CurrentVersion или конкретная версия.</summary>
public sealed class DbWorkflowRepository(DbContextOptions<FlowForgeDbContext> options) : IWorkflowRepository
{
    public async Task SaveAsync(WorkflowDefinition definition, CancellationToken ct = default)
    {
        await using var db = new FlowForgeDbContext(options);
        var workflow = await db.Workflows.FindAsync([definition.Id], ct);
        if (workflow is null)
        {
            workflow = new WorkflowEntity
            {
                Id = definition.Id,
                TenantId = "default",
                Name = definition.Metadata.Name,
                Description = definition.Metadata.Description,
                CurrentVersion = definition.Version,
                CreatedAt = DateTime.UtcNow,
            };
            db.Workflows.Add(workflow);
        }
        else
        {
            workflow.Name = definition.Metadata.Name;
            workflow.Description = definition.Metadata.Description;
            workflow.CurrentVersion = definition.Version;
            workflow.UpdatedAt = DateTime.UtcNow;
        }

        var version = await db.WorkflowVersions.FindAsync([definition.Id, definition.Version], ct);
        if (version is null)
        {
            db.WorkflowVersions.Add(new WorkflowVersionEntity
            {
                WorkflowId = definition.Id,
                Version = definition.Version,
                TenantId = "default",
                DefinitionJson = definition.ToJson().ToJsonString(),
                CreatedAt = DateTime.UtcNow,
            });
        }
        else
        {
            version.DefinitionJson = definition.ToJson().ToJsonString();
        }

        await db.SaveChangesAsync(ct);
    }

    public async Task<WorkflowDefinition?> GetAsync(
        string workflowId, string? version = null, CancellationToken ct = default)
    {
        await using var db = new FlowForgeDbContext(options);
        var versionValue = version;
        if (versionValue is null)
        {
            var workflow = await db.Workflows.AsNoTracking()
                .SingleOrDefaultAsync(w => w.Id == workflowId, ct);
            if (workflow is null)
                return null;
            versionValue = workflow.CurrentVersion;
        }

        var row = await db.WorkflowVersions.AsNoTracking()
            .SingleOrDefaultAsync(v => v.WorkflowId == workflowId && v.Version == versionValue, ct);
        return row is null ? null : WorkflowDefinition.Parse(JsonNode.Parse(row.DefinitionJson)!.AsObject());
    }

    public async Task<IReadOnlyList<WorkflowDefinition>> ListAsync(CancellationToken ct = default)
    {
        await using var db = new FlowForgeDbContext(options);
        var ids = await db.Workflows.AsNoTracking().OrderBy(w => w.Id)
            .Select(w => new { w.Id, w.CurrentVersion }).ToListAsync(ct);
        var result = new List<WorkflowDefinition>();
        foreach (var (id, current) in ids.Select(w => (w.Id, w.CurrentVersion)))
        {
            var definition = await GetAsync(id, current, ct);
            if (definition is not null)
                result.Add(definition);
        }

        return result;
    }
}

public sealed class DbCheckpointStore(DbContextOptions<FlowForgeDbContext> options) : ICheckpointStore
{
    public async Task SaveAsync(BlockCheckpoint checkpoint, CancellationToken ct = default)
    {
        await using var db = new FlowForgeDbContext(options);
        db.Checkpoints.Add(new CheckpointEntity
        {
            RunId = checkpoint.RunId,
            TenantId = "default",
            BlockId = checkpoint.BlockId,
            BlockType = checkpoint.BlockType,
            Attempt = checkpoint.Attempt,
            ResultRef = checkpoint.ResultRef,
            SavedAt = checkpoint.SavedAt.UtcDateTime,
        });
        await db.SaveChangesAsync(ct);
    }
}

/// <summary>Идемпотентность §9: pending → succeeded с результатом; TTL-поле ExpiresAt.</summary>
public sealed class DbIdempotencyStore(DbContextOptions<FlowForgeDbContext> options) : IIdempotencyStore
{
    public async Task<IdempotencyRecord?> GetAsync(string key, CancellationToken ct = default)
    {
        await using var db = new FlowForgeDbContext(options);
        var row = await db.Idempotency.FindAsync([key], ct);
        return row is null ? null : new IdempotencyRecord(
            row.Key, row.Status, FromJson(row.ResultJson), row.ExternalId,
            new DateTimeOffset(row.CreatedAt, TimeSpan.Zero),
            row.ExpiresAt is { } e ? new DateTimeOffset(e, TimeSpan.Zero) : null);
    }

    public async Task SetPendingAsync(string key, CancellationToken ct = default)
    {
        await using var db = new FlowForgeDbContext(options);
        var row = await db.Idempotency.FindAsync([key], ct);
        if (row is null)
        {
            db.Idempotency.Add(new IdempotencyEntity
            {
                Key = key,
                TenantId = "default",
                Status = "pending",
                CreatedAt = DateTime.UtcNow,
            });
        }
        else if (row.Status != "succeeded")
        {
            row.Status = "pending";
        }

        await db.SaveChangesAsync(ct);
    }

    public async Task SetSucceededAsync(string key, BlockResult result, CancellationToken ct = default)
    {
        await using var db = new FlowForgeDbContext(options);
        var row = await db.Idempotency.FindAsync([key], ct);
        if (row is null)
        {
            row = new IdempotencyEntity { Key = key, TenantId = "default", CreatedAt = DateTime.UtcNow };
            db.Idempotency.Add(row);
        }

        row.Status = "succeeded";
        row.ResultJson = ToJson(result);
        row.ExternalId = result.ExternalId;
        await db.SaveChangesAsync(ct);
    }

    /// <summary>B5 (аудит 2026-12-29): атомарный claim — INSERT pending «если ключ свободен»;
    /// конфликт PK (ключ уже занят pending/succeeded другого исполнителя) → false.</summary>
    public async Task<bool> TryClaimAsync(string key, CancellationToken ct = default)
    {
        await using var db = new FlowForgeDbContext(options);
        db.Idempotency.Add(new IdempotencyEntity
        {
            Key = key,
            TenantId = "default",
            Status = "pending",
            CreatedAt = DateTime.UtcNow,
        });
        try
        {
            await db.SaveChangesAsync(ct);
            return true;
        }
        catch (DbUpdateException)
        {
            return false;   // ключ уже занят
        }
    }

    internal static string ToJson(BlockResult result)
    {
        var ports = new JsonObject();
        foreach (var (port, items) in result.EffectivePorts)
        {
            ports[port] = new JsonArray([.. items.Select(item => new JsonObject
            {
                ["json"] = item.Json.DeepClone(),
                ["binaryRefs"] = new JsonArray([.. item.BinaryRefs.Select(r => JsonValue.Create(r))]),
                ["lineage"] = new JsonArray([.. item.Lineage.Select(l => new JsonObject
                {
                    ["blockId"] = l.BlockId, ["port"] = l.Port,
                })]),
            })]);
        }

        return new JsonObject
        {
            ["ports"] = ports,
            ["outcome"] = result.Outcome.ToString(),
            ["externalId"] = result.ExternalId,
            ["errorCode"] = result.ErrorCode,
        }.ToJsonString();
    }

    internal static BlockResult FromJson(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
            return new BlockResult();
        var root = JsonNode.Parse(json)!.AsObject();
        var ports = new Dictionary<string, List<Item>>(StringComparer.Ordinal);
        foreach (var (port, items) in root["ports"]!.AsObject())
        {
            var list = new List<Item>();
            foreach (var raw in items!.AsArray())
            {
                var obj = raw!.AsObject();
                IReadOnlyList<string> refs = obj["binaryRefs"] is { } r
                    ? [.. r.AsArray().Select(x => (string)x!)]
                    : [];
                IReadOnlyList<LineageEntry> lineage = obj["lineage"] is { } lin
                    ? [.. lin.AsArray().Select(x => new LineageEntry(
                        (string)x!.AsObject()["blockId"]!, (string)x.AsObject()["port"]!))]
                    : [];
                list.Add(new Item((JsonObject)obj["json"]!.DeepClone())
                {
                    BinaryRefs = refs,
                    Lineage = lineage,
                });
            }

            ports[port] = list;
        }

        return new BlockResult(
            ports,
            root["outcome"] is { } outcome
                ? Enum.Parse<BlockOutcome>(outcome.GetValue<string>())
                : BlockOutcome.Ok,
            (string?)root["externalId"],
            (string?)root["errorCode"]);
    }
}

public sealed class DbEffectJournal(DbContextOptions<FlowForgeDbContext> options) : IEffectJournal
{
    public async Task<string> WriteIntentAsync(EffectIntent intent, CancellationToken ct = default)
    {
        await using var db = new FlowForgeDbContext(options);
        var id = Guid.NewGuid().ToString("N");
        db.EffectJournal.Add(new EffectJournalEntity
        {
            Id = id,
            RunId = intent.RunId,
            BlockId = intent.BlockId,
            BlockType = intent.BlockType,
            TenantId = intent.TenantId,
            IdempotencyKey = intent.IdempotencyKey,
            Description = intent.Description,
            Status = "pending",
            WrittenAt = DateTime.UtcNow,
        });
        await db.SaveChangesAsync(ct);
        return id;
    }

    public async Task CompleteAsync(string intentId, string externalId, CancellationToken ct = default)
    {
        await using var db = new FlowForgeDbContext(options);
        var row = await db.EffectJournal.FindAsync([intentId], ct);
        if (row is not null)
        {
            row.Status = "completed";
            row.ExternalId = externalId;
            row.CompletedAt = DateTime.UtcNow;
            await db.SaveChangesAsync(ct);
        }
    }

    public async Task FailAsync(string intentId, string errorCode, CancellationToken ct = default)
    {
        await using var db = new FlowForgeDbContext(options);
        var row = await db.EffectJournal.FindAsync([intentId], ct);
        if (row is not null)
        {
            row.Status = "failed";
            row.ErrorCode = errorCode;
            row.CompletedAt = DateTime.UtcNow;
            await db.SaveChangesAsync(ct);
        }
    }
}

/// <summary>Write-only креды в PG (§7): AES-GCM at rest, per-tenant; значения только JIT-резолв.</summary>
public sealed class DbCredentialHub(
    DbContextOptions<FlowForgeDbContext> options,
    string tenantId = "default",
    CredentialHubOptions? hubOptions = null) : ICredentialResolver
{
    private const string RefPrefix = "cred://";
    private readonly byte[] _masterKey = hubOptions?.MasterKeyBase64 is { Length: > 0 } key
        ? Convert.FromBase64String(key)
        : RandomNumberGenerator.GetBytes(32);

    public string TenantId => tenantId;

    public async Task<CredentialDescriptor> UpsertAsync(
        string id, string kind, IReadOnlyDictionary<string, string> fields, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(fields);
        var cipher = AesGcmCipher.Encrypt(_masterKey, System.Text.Json.JsonSerializer.Serialize(fields));
        await using var db = new FlowForgeDbContext(options);
        var row = await db.Credentials.FindAsync([tenantId, id], ct);
        if (row is null)
        {
            db.Credentials.Add(new CredentialEntity
            {
                TenantId = tenantId, Id = id, Kind = kind,
                CipherBase64 = Convert.ToBase64String(cipher), UpdatedAt = DateTime.UtcNow,
            });
        }
        else
        {
            row.Kind = kind;
            row.CipherBase64 = Convert.ToBase64String(cipher);
            row.UpdatedAt = DateTime.UtcNow;
        }

        await db.SaveChangesAsync(ct);
        return new CredentialDescriptor(id, kind, DateTimeOffset.UtcNow);
    }

    public async Task<IReadOnlyList<CredentialDescriptor>> ListAsync(CancellationToken ct = default)
    {
        await using var db = new FlowForgeDbContext(options);
        var rows = await db.Credentials.AsNoTracking()
            .Where(c => c.TenantId == tenantId)
            .OrderBy(c => c.Id).ToListAsync(ct);
        return [.. rows.Select(c => new CredentialDescriptor(c.Id, c.Kind, new DateTimeOffset(c.UpdatedAt, TimeSpan.Zero)))];
    }

    public async Task DeleteAsync(string id, CancellationToken ct = default)
    {
        await using var db = new FlowForgeDbContext(options);
        var row = await db.Credentials.FindAsync([tenantId, id], ct);
        if (row is not null)
        {
            db.Credentials.Remove(row);
            await db.SaveChangesAsync(ct);
        }
    }

    public async Task<ResolvedCredential> ResolveAsync(string credentialRef, CancellationToken ct = default)
    {
        var id = credentialRef.StartsWith(RefPrefix, StringComparison.Ordinal)
            ? credentialRef[RefPrefix.Length..]
            : credentialRef;
        await using var db = new FlowForgeDbContext(options);
        var row = await db.Credentials.AsNoTracking()
            .SingleOrDefaultAsync(c => c.TenantId == tenantId && c.Id == id, ct)
            ?? throw new KeyNotFoundException($"кред {credentialRef} не найден (тенант {tenantId})");
        var payload = AesGcmCipher.Decrypt(_masterKey, Convert.FromBase64String(row.CipherBase64));
        var fields = System.Text.Json.JsonSerializer.Deserialize<Dictionary<string, string>>(payload)
            ?? throw new InvalidOperationException("пустой payload креда");
        return new ResolvedCredential(credentialRef, row.Kind, fields);
    }
}

/// <summary>BinaryStore §1.3: в БД — только ссылки; байты — файлами по sha256, per-tenant.</summary>
public sealed class DbBinaryStore(
    DbContextOptions<FlowForgeDbContext> options,
    string tenantId = "default",
    string? directory = null) : IBinaryStore
{
    private readonly string _directory = directory
        ?? Path.Combine(Path.GetTempPath(), "flowforge-binaries");

    public async Task<string> PutAsync(Stream stream, string? contentType, CancellationToken ct)
    {
        Directory.CreateDirectory(_directory);
        using var sha = SHA256.Create();
        var bytes = await ReadAllAsync(stream, ct);
        var hash = Convert.ToHexString(sha.ComputeHash(bytes)).ToLowerInvariant();
        var reference = $"bin://{tenantId}/{hash}";
        var path = Path.Combine(_directory, $"{tenantId}_{hash}.bin");
        if (!File.Exists(path))
            await File.WriteAllBytesAsync(path, bytes, ct);

        await using var db = new FlowForgeDbContext(options);
        if (await db.Binaries.FindAsync([reference], ct) is null)
        {
            db.Binaries.Add(new BinaryEntity
            {
                Reference = reference,
                TenantId = tenantId,
                ContentType = contentType ?? "application/octet-stream",
                SizeBytes = bytes.Length,
                Sha256 = hash,
                StoragePath = path,
                CreatedAt = DateTime.UtcNow,
            });
            await db.SaveChangesAsync(ct);
        }

        return reference;
    }

    public async Task<Stream> GetAsync(string reference, CancellationToken ct)
    {
        await using var db = new FlowForgeDbContext(options);
        var row = await db.Binaries.AsNoTracking()
            .SingleOrDefaultAsync(x => x.Reference == reference && x.TenantId == tenantId, ct)
            ?? throw new KeyNotFoundException($"binary {reference} не найден (тенант {tenantId})");
        var bytes = await File.ReadAllBytesAsync(row.StoragePath, ct);
        return new MemoryStream(bytes);
    }

    public async Task DeleteAsync(string reference, CancellationToken ct)
    {
        await using var db = new FlowForgeDbContext(options);
        var row = await db.Binaries.FindAsync([reference], ct);
        if (row is not null)
        {
            db.Binaries.Remove(row);
            await db.SaveChangesAsync(ct);
            if (File.Exists(row.StoragePath))
                File.Delete(row.StoragePath);
        }
    }

    private static async Task<byte[]> ReadAllAsync(Stream stream, CancellationToken ct)
    {
        using var memory = new MemoryStream();
        await stream.CopyToAsync(memory, ct);
        return memory.ToArray();
    }
}

/// <summary>Аудит-след §11.7 → audit_log (неизменяемый, только вставка; форма AuditEntry).</summary>
public sealed class DbAuditSink(DbContextOptions<FlowForgeDbContext> options) : IAuditSink
{
    public async Task AuditAsync(AuditEntry entry, CancellationToken ct = default)
    {
        await using var db = new FlowForgeDbContext(options);
        db.AuditLog.Add(new AuditLogEntity
        {
            TenantId = entry.TenantId,
            RunId = entry.RunId,
            BlockId = entry.BlockId,
            BlockType = entry.BlockType,
            Action = entry.Action,
            Actor = entry.Actor,
            ErrorCode = entry.ErrorCode,
            At = entry.At.UtcDateTime,
        });
        await db.SaveChangesAsync(ct);
    }
}
