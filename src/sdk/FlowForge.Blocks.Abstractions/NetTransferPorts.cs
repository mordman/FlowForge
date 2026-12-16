using System.Text.Json.Nodes;

namespace FlowForge.Blocks;

/// <summary>Направление файловой передачи (§4.7).</summary>
public enum TransferDirection
{
    Download,
    Upload,
}

/// <summary>Порт FTP (§4.7 NET-05): реализация FluentFtpTransfer в Std; интеграционные
/// проверки с живым сервером — матрица §16.</summary>
public interface IFtpTransfer
{
    Task<TransferReport> TransferAsync(
        TransferDirection direction, string host, int port, string username, string password,
        string remotePath, Stream payload, CancellationToken ct);
}

/// <summary>Порт SFTP (§4.7 NET-06): реализация SshNetSftpTransfer в Std.</summary>
public interface ISftpTransfer
{
    Task<TransferReport> TransferAsync(
        TransferDirection direction, string host, int port, string username, string password,
        string remotePath, Stream payload, CancellationToken ct);
}

/// <summary>Порт объектного хранилища S3-совместимого (§4.7 NET-07): MinioObjectStorage в Std.</summary>
public interface IObjectStorage
{
    Task<TransferReport> PutAsync(
        string bucket, string objectName, Stream payload, CancellationToken ct);

    Task<TransferReport> GetAsync(
        string bucket, string objectName, Stream target, CancellationToken ct);

    Task<IReadOnlyList<string>> ListAsync(
        string bucket, string prefix, int maxKeys, CancellationToken ct);

    Task DeleteAsync(string bucket, string objectName, CancellationToken ct);
}

/// <summary>Порт SMB-передачи (§4.7 NET-08): UncSmbTransfer (сетевые/UNC-пути) в Std;
/// доменная аутентификация — инфраструктурный слайс (§16).</summary>
public interface ISmbTransfer
{
    Task<TransferReport> TransferAsync(
        TransferDirection direction, string uncPath, Stream payload, CancellationToken ct);
}

/// <summary>Отчёт о передаче (байты, длительность, цель).</summary>
public sealed record TransferReport(
    TransferDirection Direction,
    string Destination,
    long Bytes,
    long DurationMs);
