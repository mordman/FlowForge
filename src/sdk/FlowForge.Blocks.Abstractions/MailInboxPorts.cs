namespace FlowForge.Blocks;

/// <summary>Полученное письмо (§4.11 RCV-01).</summary>
public sealed record ReceivedMail(
    string From,
    IReadOnlyList<string> To,
    string Subject,
    DateTimeOffset ReceivedAt,
    string BodyText);

/// <summary>Запрос к почтовому ящику: сервер и креды — из CredentialHub (write-only).</summary>
public sealed record MailInboxQuery(
    string Host,
    int Port,
    bool UseSsl,
    string? UserName,
    string? Password,
    string Folder,
    int MaxMessages);

/// <summary>Порт IMAP-ящика (§4.11 RCV-01): реализация MailKitImapInbox в Std;
/// параметры сервера — только из cred://.</summary>
public interface IMailInbox
{
    Task<IReadOnlyList<ReceivedMail>> FetchAsync(MailInboxQuery query, CancellationToken ct);
}
