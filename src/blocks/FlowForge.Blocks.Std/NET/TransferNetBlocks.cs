using System.Text.Json.Nodes;
using FlowForge.Expressions;

namespace FlowForge.Blocks.Std;

/// <summary>Общее для FTP/SFTP/S3/SMB-блоков (§4.7): endpoint-креды + пути через IFileStorage.</summary>
internal static class TransferBlockSupport
{
    public static async Task<(string Host, int Port, string Username, string Password)> ResolveEndpointAsync(
        BlockContext ctx, string blockName, int defaultPort, CancellationToken ct)
    {
        var host = ctx.Config.Get<string>("host")
            ?? throw new InvalidOperationException($"{blockName}: config.host обязателен");
        var port = ctx.Config.Get<int?>("port") ?? defaultPort;
        var credential = ctx.Config.Get<string>("credential");
        if (credential is { Length: > 0 })
        {
            var resolved = await ctx.Credentials.ResolveAsync(credential, ct);
            return (host, port, resolved["username"] ?? "", resolved["password"] ?? "");
        }

        return (host, port, ctx.Config.Get<string>("username") ?? "", ctx.Config.Get<string>("password") ?? "");
    }

    public static string ResolvePath(BlockContext ctx, string key, string blockName)
    {
        var engine = new ExpressionEngine();
        var ectx = ExpressionBridge.Context(ctx, ctx.Input.Items.FirstOrDefault());
        return engine.Interpolate(ctx.Config.Get<string>(key)
            ?? throw new InvalidOperationException($"{blockName}: config.{key} обязателен"), ectx);
    }

    public static Item ReportItem(Item item, TransferReport report)
    {
        return item.WithJson(j =>
        {
            j["direction"] = report.Direction.ToString().ToLowerInvariant();
            j["destination"] = report.Destination;
            j["bytes"] = report.Bytes;
            j["durationMs"] = report.DurationMs;
            return j;
        });
    }
}

/// <summary>NET-05 FtpTransfer: файл FTP↔IFileStorage через IFtpTransfer (§4.7).</summary>
[Block("NET.FtpTransfer", "1.0.0", Category = "NET", DisplayName = "FtpTransfer (FTP)")]
public sealed class FtpTransferBlock(IFtpTransfer ftp, IFileStorage files) : IBlock
{
    public string TypeId => "NET.FtpTransfer";
    public string Version => "1.0.0";

    public BlockSchema Schema => new(TypeId, Version, BlockSchemas.Parse("""
        {
          "type": "object",
          "properties": {
            "direction": { "type": "string", "enum": ["download", "upload"], "default": "download" },
            "host": { "type": "string" },
            "port": { "type": "integer", "default": 21 },
            "credential": { "type": "string", "title": "cred:// (username, password)" },
            "remotePath": { "type": "string", "title": "Путь на FTP (выражение)" },
            "localPath": { "type": "string", "title": "Путь в IFileStorage (выражение)" }
          },
          "required": ["host", "remotePath", "localPath"]
        }
        """));

    public async Task<BlockResult> ExecuteAsync(BlockContext ctx, CancellationToken ct)
    {
        var (host, port, username, password) = await TransferBlockSupport.ResolveEndpointAsync(ctx, TypeId, 21, ct);
        var remotePath = TransferBlockSupport.ResolvePath(ctx, "remotePath", TypeId);
        var localPath = TransferBlockSupport.ResolvePath(ctx, "localPath", TypeId);
        var direction = ParseDirection(ctx.Config.Get<string>("direction") ?? "download");

        if (direction == TransferDirection.Download)
        {
            await using var target = new MemoryStream();
            var report = await ftp.TransferAsync(
                direction, host, port, username, password, remotePath, target, ct);
            target.Position = 0;
            await files.WriteAsync(localPath, target, ct);
            return Single(ctx, report);
        }

        await using var source = await files.ReadAsync(localPath, ct);
        var uploadReport = await ftp.TransferAsync(
            direction, host, port, username, password, remotePath, source, ct);
        return Single(ctx, uploadReport);
    }

    private static BlockResult Single(BlockContext ctx, TransferReport report)
        => new(new Dictionary<string, List<Item>>
        {
            ["main"] = [TransferBlockSupport.ReportItem(new Item(new JsonObject()), report)],
        });

    internal static TransferDirection ParseDirection(string configured)
        => configured == "upload" ? TransferDirection.Upload : TransferDirection.Download;
}

/// <summary>NET-06 SftpTransfer: файл SFTP↔IFileStorage через ISftpTransfer (§4.7).</summary>
[Block("NET.SftpTransfer", "1.0.0", Category = "NET", DisplayName = "SftpTransfer (SFTP)")]
public sealed class SftpTransferBlock(ISftpTransfer sftp, IFileStorage files) : IBlock
{
    public string TypeId => "NET.SftpTransfer";
    public string Version => "1.0.0";

    public BlockSchema Schema => new(TypeId, Version, BlockSchemas.Parse("""
        {
          "type": "object",
          "properties": {
            "direction": { "type": "string", "enum": ["download", "upload"], "default": "download" },
            "host": { "type": "string" },
            "port": { "type": "integer", "default": 22 },
            "credential": { "type": "string" },
            "remotePath": { "type": "string" },
            "localPath": { "type": "string" }
          },
          "required": ["host", "remotePath", "localPath"]
        }
        """));

    public async Task<BlockResult> ExecuteAsync(BlockContext ctx, CancellationToken ct)
    {
        var (host, port, username, password) = await TransferBlockSupport.ResolveEndpointAsync(ctx, TypeId, 22, ct);
        var remotePath = TransferBlockSupport.ResolvePath(ctx, "remotePath", TypeId);
        var localPath = TransferBlockSupport.ResolvePath(ctx, "localPath", TypeId);
        var direction = FtpTransferBlock.ParseDirection(ctx.Config.Get<string>("direction") ?? "download");

        TransferReport report;
        if (direction == TransferDirection.Download)
        {
            await using var target = new MemoryStream();
            report = await sftp.TransferAsync(direction, host, port, username, password, remotePath, target, ct);
            target.Position = 0;
            await files.WriteAsync(localPath, target, ct);
        }
        else
        {
            await using var source = await files.ReadAsync(localPath, ct);
            report = await sftp.TransferAsync(direction, host, port, username, password, remotePath, source, ct);
        }

        return new BlockResult(new Dictionary<string, List<Item>>
        {
            ["main"] = [TransferBlockSupport.ReportItem(new Item(new JsonObject()), report)],
        });
    }
}

/// <summary>NET-07 S3Object: put/get/list/delete в S3-совместимом хранилище (§4.7).</summary>
[Block("NET.S3Object", "1.0.0", Category = "NET", DisplayName = "S3Object (объекты)")]
public sealed class S3ObjectBlock(IObjectStorage objects, IFileStorage files) : IBlock
{
    public string TypeId => "NET.S3Object";
    public string Version => "1.0.0";

    public BlockSchema Schema => new(TypeId, Version, BlockSchemas.Parse("""
        {
          "type": "object",
          "properties": {
            "operation": { "type": "string", "enum": ["put", "get", "list", "delete"], "default": "list" },
            "bucket": { "type": "string" },
            "objectName": { "type": "string", "title": "Ключ объекта (выражение)" },
            "prefix": { "type": "string", "title": "Префикс для list (выражение)" },
            "localPath": { "type": "string", "title": "Путь в IFileStorage для put/get" },
            "maxKeys": { "type": "integer", "default": 100 }
          },
          "required": ["operation", "bucket"]
        }
        """));

    public async Task<BlockResult> ExecuteAsync(BlockContext ctx, CancellationToken ct)
    {
        var bucket = ctx.Config.Get<string>("bucket")
            ?? throw new InvalidOperationException("NET.S3Object: config.bucket обязателен");
        var operation = ctx.Config.Get<string>("operation") ?? "list";

        switch (operation)
        {
            case "put":
            {
                var objectName = TransferBlockSupport.ResolvePath(ctx, "objectName", TypeId);
                var localPath = TransferBlockSupport.ResolvePath(ctx, "localPath", TypeId);
                await using var source = await files.ReadAsync(localPath, ct);
                var report = await objects.PutAsync(bucket, objectName, source, ct);
                return new BlockResult(new Dictionary<string, List<Item>>
                {
                    ["main"] = [TransferBlockSupport.ReportItem(new Item(new JsonObject
                    {
                        ["bucket"] = bucket, ["objectName"] = objectName,
                    }), report)],
                });
            }

            case "get":
            {
                var objectName = TransferBlockSupport.ResolvePath(ctx, "objectName", TypeId);
                var localPath = TransferBlockSupport.ResolvePath(ctx, "localPath", TypeId);
                await using var target = new MemoryStream();
                var report = await objects.GetAsync(bucket, objectName, target, ct);
                target.Position = 0;
                await files.WriteAsync(localPath, target, ct);
                return new BlockResult(new Dictionary<string, List<Item>>
                {
                    ["main"] = [TransferBlockSupport.ReportItem(new Item(new JsonObject
                    {
                        ["bucket"] = bucket, ["objectName"] = objectName,
                    }), report)],
                });
            }

            case "delete":
            {
                var objectName = TransferBlockSupport.ResolvePath(ctx, "objectName", TypeId);
                await objects.DeleteAsync(bucket, objectName, ct);
                return new BlockResult(new Dictionary<string, List<Item>>
                {
                    ["main"] = [new Item(new JsonObject
                    {
                        ["deleted"] = true, ["bucket"] = bucket, ["objectName"] = objectName,
                    })],
                });
            }

            default:
            {
                var prefix = ctx.Config.Get<string>("prefix") is { Length: > 0 } raw
                    ? TransferBlockSupport.ResolvePath(ctx, "prefix", TypeId) : "";
                var keys = await objects.ListAsync(bucket, prefix,
                    Math.Max(1, ctx.Config.Get<int?>("maxKeys") ?? 100), ct);
                return new BlockResult(new Dictionary<string, List<Item>>
                {
                    ["main"] = [.. keys.Select(key => new Item(new JsonObject
                    {
                        ["bucket"] = bucket, ["objectName"] = key,
                    }))],
                });
            }
        }
    }
}

/// <summary>NET-08 SmbCopy: файл UNC-путь↔IFileStorage через ISmbTransfer (§4.7).</summary>
[Block("NET.SmbCopy", "1.0.0", Category = "NET", DisplayName = "SmbCopy (SMB/UNC)")]
public sealed class SmbCopyBlock(ISmbTransfer smb, IFileStorage files) : IBlock
{
    public string TypeId => "NET.SmbCopy";
    public string Version => "1.0.0";

    public BlockSchema Schema => new(TypeId, Version, BlockSchemas.Parse("""
        {
          "type": "object",
          "properties": {
            "direction": { "type": "string", "enum": ["download", "upload"], "default": "download" },
            "uncPath": { "type": "string", "title": "UNC/сетевой путь (выражение)" },
            "localPath": { "type": "string", "title": "Путь в IFileStorage (выражение)" }
          },
          "required": ["uncPath", "localPath"]
        }
        """));

    public async Task<BlockResult> ExecuteAsync(BlockContext ctx, CancellationToken ct)
    {
        var uncPath = TransferBlockSupport.ResolvePath(ctx, "uncPath", TypeId);
        var localPath = TransferBlockSupport.ResolvePath(ctx, "localPath", TypeId);
        var direction = FtpTransferBlock.ParseDirection(ctx.Config.Get<string>("direction") ?? "download");

        TransferReport report;
        if (direction == TransferDirection.Download)
        {
            await using var target = new MemoryStream();
            report = await smb.TransferAsync(direction, uncPath, target, ct);
            target.Position = 0;
            await files.WriteAsync(localPath, target, ct);
        }
        else
        {
            await using var source = await files.ReadAsync(localPath, ct);
            report = await smb.TransferAsync(direction, uncPath, source, ct);
        }

        return new BlockResult(new Dictionary<string, List<Item>>
        {
            ["main"] = [TransferBlockSupport.ReportItem(new Item(new JsonObject()), report)],
        });
    }
}
