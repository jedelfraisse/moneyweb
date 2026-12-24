using MoneyWeb.Data.Models;

namespace MoneyWeb.Data.Repositories.Interfaces;

public interface ISignInEmailAttemptRepository
{
    /// <summary>Adds the attempt, then deletes all but the newest <paramref name="keep"/>.</summary>
    Task AddAndTrimAsync(SignInEmailAttempt attempt, int keep);

    /// <summary>Marks the attempt that sent <paramref name="messageId"/> as bounced. Returns how many were marked.</summary>
    Task<int> MarkBouncedAsync(string messageId, DateTime bouncedAtUtc, string reason);
}
