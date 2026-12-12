using System.Net;
using System.Net.Mail;
using System.Net.Mime;
using System.Text;

namespace VeganAdda.Web.Services;

public interface ISanctionEmailSender
{
    bool IsConfigured { get; }
    Task Send(string recipient, SanctionEmail email, CancellationToken cancellationToken = default);
}

/// <summary>What the member is told. The reason is the administrator's member-facing text.</summary>
public sealed record SanctionEmail(string Name, bool Banned, DateTimeOffset? Until, string Reason);

public sealed class SanctionEmailSender(SmtpMailer mailer) : ISanctionEmailSender
{
    public bool IsConfigured => mailer.IsConfigured;

    public async Task Send(string recipient, SanctionEmail email, CancellationToken cancellationToken = default)
    {
        if (!IsConfigured) throw new InvalidOperationException("Sanction email delivery is not configured.");
        if (!MailAddress.TryCreate(recipient, out var to)) throw new InvalidOperationException("Firebase did not provide a valid email address.");
        using var message = Compose(mailer.From, to, email, mailer.AppUrl);
        await mailer.Send(message, cancellationToken);
    }

    public static string Subject(SanctionEmail email) =>
        email.Banned ? "Your VeganAdda account has been banned" : "Your VeganAdda account has been suspended";

    public static MailMessage Compose(MailAddress from, MailAddress to, SanctionEmail email, string appUrl)
    {
        var message = new MailMessage { From = from, Subject = Subject(email), SubjectEncoding = Encoding.UTF8, BodyEncoding = Encoding.UTF8 };
        message.To.Add(to);
        var signIn = $"{appUrl}/signin";
        message.AlternateViews.Add(AlternateView.CreateAlternateViewFromString(PlainText(email, signIn), Encoding.UTF8, MediaTypeNames.Text.Plain));
        message.AlternateViews.Add(AlternateView.CreateAlternateViewFromString(Html(email, signIn), Encoding.UTF8, MediaTypeNames.Text.Html));
        return message;
    }

    private static string Status(SanctionEmail email) => email.Banned
        ? "Your VeganAdda account has been permanently banned."
        : email.Until is { } until
            ? $"Your VeganAdda account has been suspended until {until:d MMMM yyyy, HH:mm} UTC. You can sign in again after that."
            : "Your VeganAdda account has been suspended.";

    private const string Appeal = "If you think this is a mistake, sign in with the same Google account to send one appeal to the community team.";

    public static string PlainText(SanctionEmail email, string signInUrl) =>
        $"Hello {email.Name},\r\n\r\n{Status(email)}\r\n\r\nReason: {email.Reason}\r\n\r\n" +
        "While your account is blocked, your profile is hidden and you can't send messages.\r\n\r\n" +
        $"{Appeal}\r\n{signInUrl}\r\n\r\nVeganAdda community team\r\n";

    public static string Html(SanctionEmail email, string signInUrl)
    {
        string E(string value) => WebUtility.HtmlEncode(value);
        return $"""
            <!doctype html>
            <html lang="en">
            <head><meta charset="utf-8"><meta name="viewport" content="width=device-width, initial-scale=1"><title>{E(Subject(email))}</title></head>
            <body style="margin:0;padding:0;background:#f4f7f2;">
            <table role="presentation" width="100%" cellpadding="0" cellspacing="0" style="background:#f4f7f2;">
            <tr><td align="center" style="padding:24px 12px;">
            <table role="presentation" width="100%" cellpadding="0" cellspacing="0" style="max-width:560px;background:#ffffff;border-radius:12px;font-family:Arial,Helvetica,sans-serif;color:#1f2a1f;">
            <tr><td style="padding:28px 28px 8px;font-size:20px;font-weight:bold;color:#2e7d32;">VeganAdda</td></tr>
            <tr><td style="padding:8px 28px;font-size:16px;line-height:1.5;">
            <p style="margin:0 0 16px;">Hello {E(email.Name)},</p>
            <p style="margin:0 0 16px;">{E(Status(email))}</p>
            <p style="margin:0 0 16px;"><strong>Reason:</strong> <span style="white-space:pre-wrap;">{E(email.Reason)}</span></p>
            <p style="margin:0 0 16px;">While your account is blocked, your profile is hidden and you can't send messages.</p>
            <p style="margin:0 0 16px;font-size:14px;color:#5b665b;">{E(Appeal)} <a href="{E(signInUrl)}" style="color:#2e7d32;">{E(signInUrl)}</a></p>
            </td></tr>
            <tr><td style="padding:8px 28px 28px;font-size:15px;">VeganAdda community team</td></tr>
            </table>
            </td></tr>
            </table>
            </body>
            </html>
            """;
    }
}
