using FlowForge.Blocks;
using MailKit.Net.Imap;
using MimeKit;

namespace FlowForge.Blocks.Std;

/// <summary>IMailInbox на MailKit 5.1 IMAP (§4.11 RCV-01).</summary>
public sealed class MailKitImapInbox : IMailInbox
{
    public async Task<IReadOnlyList<ReceivedMail>> FetchAsync(
        MailInboxQuery query, CancellationToken ct)
    {
        using var client = new ImapClient();
        await client.ConnectAsync(query.Host, query.Port, query.UseSsl, ct);
        try
        {
            if (query.UserName is { Length: > 0 })
                await client.AuthenticateAsync(query.UserName, query.Password ?? "", ct);
            var folder = client.GetFolder(query.Folder);
            folder.Open(MailKit.FolderAccess.ReadOnly);
            var last = Math.Max(0, folder.Count - query.MaxMessages);
            var result = new List<ReceivedMail>();
            for (var i = folder.Count - 1; i >= last; i--)
            {
                var message = await folder.GetMessageAsync(i, ct);
                result.Add(new ReceivedMail(
                    message.From.ToString(),
                    [.. message.To.Select(t => t.ToString())],
                    message.Subject ?? "",
                    message.Date,
                    message.TextBody ?? ""));
            }

            return result;
        }
        finally
        {
            await client.DisconnectAsync(true, ct);
        }
    }
}
