using System.Net;
using System.Net.Mail;
using FlowForge.Blocks;

namespace FlowForge.Blocks.Std.Infra;

/// <summary>SMTP через System.Net.Mail (SND-01, §4.11). Продакшн-адаптер на MailKit — M2 (ADR-лицензии).</summary>
public sealed class SystemNetSmtpClient : ISmtpClient
{
    public async Task SendAsync(SmtpDelivery delivery, CancellationToken ct)
    {
        using var message = new MailMessage
        {
            From = new MailAddress(delivery.From),
            Subject = delivery.Subject,
            Body = delivery.HtmlBody ?? delivery.TextBody ?? string.Empty,
            IsBodyHtml = delivery.HtmlBody is not null,
        };
        foreach (var to in delivery.To)
            message.To.Add(new MailAddress(to));
        foreach (var attachment in delivery.Attachments)
            message.Attachments.Add(new Attachment(attachment.Content, attachment.FileName));

        using var client = new SmtpClient(delivery.Host, delivery.Port)
        {
            EnableSsl = delivery.UseSsl,
            Credentials = string.IsNullOrEmpty(delivery.UserName)
                ? null
                : new NetworkCredential(delivery.UserName, delivery.Password),
        };
        await client.SendMailAsync(message, ct);
    }
}
