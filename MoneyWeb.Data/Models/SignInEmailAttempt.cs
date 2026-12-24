namespace MoneyWeb.Data.Models;

/// <summary>
/// One sign-in code request: who asked, from where, and what the mail server said. The code is never stored.
/// Only the newest 100 are kept, so a blocked mailbox can be traced back to what was sent just before.
/// </summary>
public class SignInEmailAttempt
{
    public long Id { get; set; }
    public DateTime AttemptedAtUtc { get; set; }
    /// <summary>As typed (trimmed, lower case), even when it isn't a valid address.</summary>
    public string Email { get; set; } = string.Empty;
    public string? ClientIp { get; set; }
    public string? UserAgent { get; set; }
    public string? Host { get; set; }
    /// <summary>Sent, NotSentInDevelopment, SendFailed, NotSetUp, Paused, TooSoon, RateLimited, InvalidEmail.</summary>
    public string Outcome { get; set; } = string.Empty;
    /// <summary>The mailbox that logged in to send, when a send was tried.</summary>
    public string? SmtpAccount { get; set; }
    /// <summary>The mail server's reply or other failure, exception types included.</summary>
    public string? Error { get; set; }
    public int? DurationMs { get; set; }
    /// <summary>The sent email's Message-Id (no angle brackets), which a bounce names.</summary>
    public string? MessageId { get; set; }
    /// <summary>When the bounce check found it bounced.</summary>
    public DateTime? BouncedAtUtc { get; set; }
    /// <summary>What the bounce said, e.g. "550 5.7.1 Sender blocked".</summary>
    public string? BounceReason { get; set; }
}
