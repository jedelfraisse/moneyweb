using System.Net;
using Delfraisse.Mail;
using MoneyWeb.Data.Models;

namespace MoneyWeb.Blazor.Services.Email;

/// <summary>
/// The "you're approved" email an admin can send from Admin → Users when approving an account. The admin sees and can
/// edit the default subject and text before it goes; it's sent through the shared mail package as a notice (no
/// per-address limit, held while sending is paused, never sent in Development).
/// </summary>
public class ApprovalEmailService(MailService mail, ILogger<ApprovalEmailService> logger)
{
    public const string DefaultSubject = "Your MoneyWeb account is approved";

    /// <summary>The starting text of the email, for the admin to edit.</summary>
    public static string BuildDefaultText(User user, string siteUrl)
    {
        var hasName = !string.IsNullOrWhiteSpace(user.DisplayName)
            && !string.Equals(user.DisplayName, user.Email, StringComparison.OrdinalIgnoreCase);
        var greeting = hasName ? $"Hi {user.DisplayName.Trim()}," : "Hi,";
        return $"""
            {greeting}

            Good news: your MoneyWeb account is approved, and everything is unlocked.

            Sign in with this email address at {siteUrl}/login and start by adding your income and bills. MoneyWeb will split them across your paychecks and show you what's safe to spend.

            If you have questions, just reply to this email.

            Thanks for joining,
            MoneyWeb
            """;
    }

    /// <summary>Sends the email. The plain text is what the admin wrote; the HTML is the same text, line for line.</summary>
    public async Task<MailSendResult> SendAsync(User user, string subject, string text)
    {
        var result = await mail.SendAsync(new MailRequest(user.Email, subject.Trim(), text.Trim())
        {
            HtmlBody = ToHtml(text.Trim()),
            Purpose = MailPurpose.Notice,
        });
        if (IsProblem(result))
            logger.LogWarning("Approval email to user {UserId} not sent: {Outcome} {Error}", user.Id, result.Outcome, result.Error);
        return result;
    }

    /// <summary>A short, human message for the admin about what happened to an email ("approval email", "invite").</summary>
    public static string Describe(MailSendResult result, string what = "approval email") => result.Outcome switch
    {
        MailSendOutcome.Sent => $"The {what} was sent.",
        MailSendOutcome.NotSentInDevelopment => $"Development never sends email, so the {what} wasn't sent (it's in the log).",
        MailSendOutcome.InvalidAddress => $"The {what} wasn't sent: their address can't receive mail.",
        MailSendOutcome.Paused => $"The {what} wasn't sent: sending is paused. See Admin → Email.",
        MailSendOutcome.NotSetUp => $"The {what} wasn't sent: the mail account isn't set up. See Admin → Email.",
        MailSendOutcome.TooSoon or MailSendOutcome.RateLimited => $"The {what} wasn't sent: the sending limit was reached. Try again later.",
        _ => $"The {what} wasn't sent: {result.Error ?? "the mail server refused it"}.",
    };

    /// <summary>Whether the admin should be warned: anything but sent (or Development's deliberate not-sending).</summary>
    public static bool IsProblem(MailSendResult result) =>
        result.Outcome is not (MailSendOutcome.Sent or MailSendOutcome.NotSentInDevelopment);

    // Paragraphs on blank lines, line breaks kept, links made clickable. Everything is HTML-encoded first.
    internal static string ToHtml(string text)
    {
        var paragraphs = text.Replace("\r\n", "\n").Split("\n\n", StringSplitOptions.RemoveEmptyEntries);
        return string.Join("\n", paragraphs.Select(p =>
            "<p>" + Linkify(WebUtility.HtmlEncode(p.Trim())).Replace("\n", "<br />") + "</p>"));
    }

    private static string Linkify(string encoded) =>
        System.Text.RegularExpressions.Regex.Replace(encoded, @"https?://[^\s<]+",
            m => $"<a href=\"{m.Value}\">{m.Value}</a>");
}
