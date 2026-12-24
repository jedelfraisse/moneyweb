using Dapper;
using Microsoft.Data.SqlClient;
using MoneyWeb.Data.Models;
using MoneyWeb.Data.Repositories.Interfaces;

namespace MoneyWeb.Data.Repositories;

public class SignInEmailAttemptRepository(string connectionString) : ISignInEmailAttemptRepository
{
    public async Task AddAndTrimAsync(SignInEmailAttempt attempt, int keep)
    {
        using var conn = new SqlConnection(connectionString);
        await conn.ExecuteAsync("""
            INSERT INTO SignInEmailAttempts (Email, ClientIp, UserAgent, Host, Outcome, SmtpAccount, Error, DurationMs, MessageId)
            VALUES (@Email, @ClientIp, @UserAgent, @Host, @Outcome, @SmtpAccount, @Error, @DurationMs, @MessageId);

            DELETE FROM SignInEmailAttempts
            WHERE Id NOT IN (SELECT TOP (@Keep) Id FROM SignInEmailAttempts ORDER BY Id DESC);
            """,
            new
            {
                Email = Truncate(attempt.Email, 256) ?? string.Empty,
                ClientIp = Truncate(attempt.ClientIp, 64),
                UserAgent = Truncate(attempt.UserAgent, 400),
                Host = Truncate(attempt.Host, 200),
                attempt.Outcome,
                SmtpAccount = Truncate(attempt.SmtpAccount, 256),
                Error = Truncate(attempt.Error, 2000),
                attempt.DurationMs,
                MessageId = Truncate(attempt.MessageId, 255),
                Keep = keep,
            });
    }

    public async Task<int> MarkBouncedAsync(string messageId, DateTime bouncedAtUtc, string reason)
    {
        using var conn = new SqlConnection(connectionString);
        return await conn.ExecuteAsync(
            "UPDATE SignInEmailAttempts SET BouncedAtUtc = @BouncedAtUtc, BounceReason = @Reason WHERE MessageId = @MessageId",
            new { MessageId = messageId, BouncedAtUtc = bouncedAtUtc, Reason = Truncate(reason, 1000) });
    }

    private static string? Truncate(string? s, int max) =>
        s is null ? null : s.Length <= max ? s : s[..max];
}
