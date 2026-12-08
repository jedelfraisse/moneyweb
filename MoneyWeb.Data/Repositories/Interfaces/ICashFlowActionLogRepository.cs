using MoneyWeb.Data.Models;

namespace MoneyWeb.Data.Repositories.Interfaces;

public interface ICashFlowActionLogRepository
{
    /// <summary>Record a clear/skip (and drop the user's entries older than 30 days).</summary>
    Task<int> CreateAsync(CashFlowActionLog log);

    Task<CashFlowActionLog?> GetByIdAsync(int id, int userId);

    /// <summary>Clears/skips from the last 30 days that haven't been undone, newest first; optionally for one account.</summary>
    Task<IEnumerable<CashFlowActionLog>> GetRecentAsync(int userId, int? bankAccountId);

    /// <summary>Mark undone. False when it already was (e.g. a double click), so the undo isn't applied twice.</summary>
    Task<bool> MarkUndoneAsync(int id, int userId);
}
