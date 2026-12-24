using Delfraisse.Mail;
using MoneyWeb.Data.Repositories.Interfaces;

namespace MoneyWeb.Blazor.Services.Email;

/// <summary>
/// Called by the shared bounce check for each delivery failure it finds in the sending mailbox: marks the sign-in
/// request it answers (same Message-Id) in the sign-in email log, with the reason ("Sender blocked" and so on).
/// </summary>
public sealed class SignInBounceHandler(ISignInEmailAttemptRepository attempts, ILogger<SignInBounceHandler> logger) : IBounceHandler
{
    public async Task HandleAsync(DeliveryFailure failure, CancellationToken cancellationToken = default)
    {
        var reason = string.Join("; ", failure.Recipients.Select(r => r.Reason));
        if (string.IsNullOrWhiteSpace(failure.OriginalMessageId))
        {
            logger.LogWarning("A delivery failure came back without the original Message-Id: {Reason}", reason);
            return;
        }

        var messageId = failure.OriginalMessageId.Trim('<', '>', ' ');
        if (await attempts.MarkBouncedAsync(messageId, failure.ReceivedAt.UtcDateTime, reason) == 0)
            logger.LogWarning("Delivery failure for {MessageId} (not in the sign-in email log): {Reason}", messageId, reason);
    }
}
