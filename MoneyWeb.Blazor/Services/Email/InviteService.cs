using Delfraisse.Mail;
using MoneyWeb.Data.Models;
using MoneyWeb.Data.Repositories.Interfaces;

namespace MoneyWeb.Blazor.Services.Email;

public record InviteResult(User? User, string? Error, MailSendResult? Mail);

/// <summary>
/// Admin → Users → Invite: makes the account for an email and name (approved now, or left pending) and can email
/// them that they're invited. The admin sees and can edit the email first. Sent as a notice through the shared mail
/// package, like the approval email.
/// </summary>
public class InviteService(
    IUserRepository userRepo,
    NewUserProvisioner provisioner,
    MailService mail,
    ILogger<InviteService> logger)
{
    public const string DefaultSubject = "You're invited to MoneyWeb";

    /// <summary>The starting text of the invite, for the admin to edit.</summary>
    public static string BuildDefaultText(string? name, bool preapproved, string siteUrl)
    {
        var greeting = string.IsNullOrWhiteSpace(name) ? "Hi," : $"Hi {name.Trim()},";
        var access = preapproved
            ? "Your account is ready and already approved, so everything is unlocked from the start."
            : "Your account is set up. Once it's approved, everything unlocks.";
        return $"""
            {greeting}

            You're invited to MoneyWeb. It helps you plan each paycheck around your bills, debts and savings, so you always know what's safe to spend.

            {access}

            To get started, go to {siteUrl}/login and sign in with this email address. There's no password: we'll email you a sign-in code. Then add your postal code on your profile, and a short note about how you plan to use MoneyWeb if you like.

            If you have questions, just reply to this email.

            See you there,
            MoneyWeb
            """;
    }

    /// <summary>Makes the account and, when asked, sends the invite. The account stays even if the email doesn't go.</summary>
    public async Task<InviteResult> InviteAsync(string rawEmail, string? name, bool preapprove, bool sendEmail, string subject, string text)
    {
        var email = NewUserProvisioner.NormalizeEmail(rawEmail ?? string.Empty);
        if (!NewUserProvisioner.IsValidEmail(email))
            return new InviteResult(null, "That isn't a valid email address.", null);
        if (await userRepo.GetByEmailAsync(email) is not null)
            return new InviteResult(null, $"{email} already has an account.", null);

        var user = await provisioner.CreateAsync(email, name, preapprove);
        logger.LogInformation("Admin invited user {UserId} (approved: {Approved})", user.Id, preapprove);
        if (!sendEmail) return new InviteResult(user, null, null);

        var result = await mail.SendAsync(new MailRequest(email, subject.Trim(), text.Trim())
        {
            HtmlBody = ApprovalEmailService.ToHtml(text.Trim()),
            Purpose = MailPurpose.Notice,
        });
        if (ApprovalEmailService.IsProblem(result))
            logger.LogWarning("Invite email to user {UserId} not sent: {Outcome} {Error}", user.Id, result.Outcome, result.Error);
        return new InviteResult(user, null, result);
    }
}
