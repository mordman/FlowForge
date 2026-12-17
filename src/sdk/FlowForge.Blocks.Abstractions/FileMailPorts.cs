namespace FlowForge.Blocks;

/// <summary>Файловое хранилище с корневым jail (§4.1): FS/ZIP-блоки не выходят за Root.
/// Пути в конфигах и item — относительные (от корня); абсолютные трактуются от корня.</summary>
public interface IFileStorage
{
    string Root { get; }

    Task<Stream> ReadAsync(string path, CancellationToken ct);

    Task WriteAsync(string path, Stream content, CancellationToken ct);

    Task CopyAsync(string fromPath, string toPath, CancellationToken ct);

    Task DeleteAsync(string path, CancellationToken ct);

    Task<bool> ExistsAsync(string path, CancellationToken ct);

    /// <summary>Дописать в конец файла (создаёт при отсутствии).</summary>
    Task AppendAsync(string path, Stream content, CancellationToken ct);

    /// <summary>Переместить/переименовать файл.</summary>
    Task MoveAsync(string fromPath, string toPath, CancellationToken ct);

    /// <summary>Файл → размер/MIME/даты; null — не существует.</summary>
    Task<FileEntry?> InfoAsync(string path, CancellationToken ct);

    /// <summary>Создать каталог (рекурсивно).</summary>
    Task CreateFolderAsync(string path, CancellationToken ct);

    /// <summary>Удалить каталог (recursive — с содержимым).</summary>
    Task DeleteFolderAsync(string path, bool recursive, CancellationToken ct);

    /// <summary>Файлы в папке; mask — glob (* и ?) по имени файла; пути в выдаче — от корня.</summary>
    Task<IReadOnlyList<FileEntry>> ListAsync(string folder, string? mask, bool recursive, CancellationToken ct);
}


/// <summary>Файл в листинге: Path — от корня хранилища.</summary>
public sealed record FileEntry(string Path, string FileName, long Size, DateTimeOffset ModifiedAt);

/// <summary>SMTP-порт для SND-01 (§4.11): параметры доставки — из CredentialHub (write-only).</summary>
public interface ISmtpClient
{
    Task SendAsync(SmtpDelivery delivery, CancellationToken ct);
}

/// <summary>Письмо к отправке: сервер и креды — из резолва cred://, не из DSL.</summary>
public sealed record SmtpDelivery(
    string Host,
    int Port,
    bool UseSsl,
    string? UserName,
    string? Password,
    string From,
    IReadOnlyList<string> To,
    string Subject,
    string? HtmlBody,
    string? TextBody,
    IReadOnlyList<EmailAttachment> Attachments);

public sealed record EmailAttachment(string FileName, Stream Content);
