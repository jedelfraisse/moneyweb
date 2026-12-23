using MoneyWeb.Data.Models;

namespace MoneyWeb.Data.Repositories.Interfaces;

public interface ISignInEmailAttemptRepository
{
    /// <summary>Adds the attempt, then deletes all but the newest <paramref name="keep"/>.</summary>
    Task AddAndTrimAsync(SignInEmailAttempt attempt, int keep);
}
