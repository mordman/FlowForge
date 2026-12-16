using System.Net;
using FlowForge.Blocks;
using FluentFTP;
using Renci.SshNet;
using Minio;
using Minio.DataModel;
using Minio.DataModel.Args;

namespace FlowForge.Blocks.Std;

/// <summary>IFtpTransfer на FluentFTP 55 (MIT) (§4.7 NET-05).</summary>
public sealed class FluentFtpTransfer : IFtpTransfer
{
    public async Task<TransferReport> TransferAsync(
        TransferDirection direction, string host, int port, string username, string password,
        string remotePath, Stream payload, CancellationToken ct)
    {
        var started = DateTimeOffset.UtcNow;
        using var client = new AsyncFtpClient(host, username, password, port);
        await client.Connect(ct);
        long bytes;
        if (direction == TransferDirection.Download)
        {
            bytes = await client.DownloadStream(payload, remotePath, token: ct) ? payload.Length : 0;
        }
        else
        {
            var progress = await client.UploadStream(payload, remotePath, token: ct);
            bytes = progress == FtpStatus.Success ? payload.Length : 0;
        }

        await client.Disconnect(ct);
        return new TransferReport(direction, $"ftp://{host}:{port}{remotePath}", bytes,
            (long)(DateTimeOffset.UtcNow - started).TotalMilliseconds);
    }
}

/// <summary>ISftpTransfer на SSH.NET 2026 (MIT) (§4.7 NET-06).</summary>
public sealed class SshNetSftpTransfer : ISftpTransfer
{
    public async Task<TransferReport> TransferAsync(
        TransferDirection direction, string host, int port, string username, string password,
        string remotePath, Stream payload, CancellationToken ct)
    {
        var started = DateTimeOffset.UtcNow;
        using var client = new SftpClient(host, port, username, password);
        client.Connect();
        try
        {
            long bytes;
            if (direction == TransferDirection.Download)
            {
                client.DownloadFile(remotePath, payload);
                bytes = payload.Length;
            }
            else
            {
                bytes = payload.Length;
                client.UploadFile(payload, remotePath);
            }

            return new TransferReport(direction, $"sftp://{host}:{port}{remotePath}", bytes,
                (long)(DateTimeOffset.UtcNow - started).TotalMilliseconds);
        }
        finally
        {
            client.Disconnect();
        }
    }
}

/// <summary>IObjectStorage на MinIO SDK 7 (Apache-2.0), S3-совместимый (§4.7 NET-07).
/// Endpoint/креды задаются хостом при регистрации (MinioObjectStorageFactory).</summary>
public sealed class MinioObjectStorage(string endpoint, string accessKey, string secretKey)
    : IObjectStorage
{
    private readonly IMinioClient _client = new MinioClient()
        .WithEndpoint(endpoint)
        .WithCredentials(accessKey, secretKey)
        .WithSSL(endpoint.StartsWith("https", StringComparison.OrdinalIgnoreCase))
        .Build();

    public async Task<TransferReport> PutAsync(
        string bucket, string objectName, Stream payload, CancellationToken ct)
    {
        var started = DateTimeOffset.UtcNow;
        await _client.PutObjectAsync(new PutObjectArgs()
            .WithBucket(bucket)
            .WithObject(objectName)
            .WithStreamData(payload)
            .WithObjectSize(payload.Length), ct);
        return new TransferReport(TransferDirection.Upload, $"s3://{bucket}/{objectName}",
            payload.Length, (long)(DateTimeOffset.UtcNow - started).TotalMilliseconds);
    }

    public async Task<TransferReport> GetAsync(
        string bucket, string objectName, Stream target, CancellationToken ct)
    {
        var started = DateTimeOffset.UtcNow;
        var stat = await _client.StatObjectAsync(
            new StatObjectArgs().WithBucket(bucket).WithObject(objectName), ct);
        await _client.GetObjectAsync(new GetObjectArgs()
            .WithBucket(bucket)
            .WithObject(objectName)
            .WithCallbackStream(stream => stream.CopyTo(target)), ct);
        return new TransferReport(TransferDirection.Download, $"s3://{bucket}/{objectName}",
            stat.Size, (long)(DateTimeOffset.UtcNow - started).TotalMilliseconds);
    }

    public async Task<IReadOnlyList<string>> ListAsync(
        string bucket, string prefix, int maxKeys, CancellationToken ct)
    {
        var items = new List<string>();
        var listing = _client.ListObjectsEnumAsync(
            new ListObjectsArgs().WithBucket(bucket).WithPrefix(prefix).WithRecursive(true), ct);
        await foreach (var item in listing)
        {
            items.Add(item.Key);
            if (items.Count >= maxKeys)
                break;
        }

        return items;
    }

    public Task DeleteAsync(string bucket, string objectName, CancellationToken ct)
        => _client.RemoveObjectAsync(
            new RemoveObjectArgs().WithBucket(bucket).WithObject(objectName), ct);
}

/// <summary>ISmbTransfer: UNC/сетевые пути через файловую систему (доменная
/// аутентификация SMB — инфраструктурный слайс §16) (§4.7 NET-08).</summary>
public sealed class UncSmbTransfer : ISmbTransfer
{
    public async Task<TransferReport> TransferAsync(
        TransferDirection direction, string uncPath, Stream payload, CancellationToken ct)
    {
        var started = DateTimeOffset.UtcNow;
        if (direction == TransferDirection.Download)
        {
            using var source = File.OpenRead(uncPath);
            var bytes = source.Length;
            await source.CopyToAsync(payload, ct);
            return new TransferReport(direction, uncPath, bytes,
                (long)(DateTimeOffset.UtcNow - started).TotalMilliseconds);
        }

        await using var target = File.Create(uncPath);
        await payload.CopyToAsync(target, ct);
        return new TransferReport(direction, uncPath, target.Length,
            (long)(DateTimeOffset.UtcNow - started).TotalMilliseconds);
    }
}
