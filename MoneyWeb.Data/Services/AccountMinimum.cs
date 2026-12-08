using MoneyWeb.Data.Models;

namespace MoneyWeb.Data.Services;

/// <summary>When an account's projected balance first drops below its "keep at least" minimum.</summary>
/// <param name="FirstDate">The first day it's below.</param>
/// <param name="LowDate">The lowest day in that stretch.</param>
/// <param name="LowBalance">The balance that day.</param>
/// <param name="Fee">What the bank charges for going below, if the user entered it.</param>
public record MinimumDip(DateOnly FirstDate, DateOnly LowDate, decimal LowBalance, decimal Minimum, decimal? Fee)
{
    public decimal Under => Minimum - LowBalance;
}

public static class AccountMinimum
{
    /// <summary>
    /// The first time the projected end-of-day balance (current balance plus pending cash flow, overdue entries
    /// counted today) drops below the account's minimum between today and <paramref name="to"/>, with the lowest
    /// point before it's back above. Null when it stays above, or the account has no minimum.
    /// </summary>
    public static MinimumDip? FindDip(BankAccount account, IEnumerable<CashFlowTransaction> pending, DateOnly today, DateOnly to)
    {
        if (account.MinimumBalance is not > 0) return null;
        var minimum = account.MinimumBalance.Value;
        var byDay = pending.Where(t => t.TransactionDate <= to)
            .GroupBy(t => t.TransactionDate < today ? today : t.TransactionDate)
            .ToDictionary(g => g.Key, g => g.Sum(t => t.Amount));

        var running = account.CurrentBalance;
        DateOnly? first = null;
        var (lowDate, low) = (today, decimal.MaxValue);
        for (var d = today; d <= to; d = d.AddDays(1))
        {
            running += byDay.GetValueOrDefault(d);
            if (running < minimum)
            {
                first ??= d;
                if (running < low) (lowDate, low) = (d, running);
            }
            else if (first is not null) break;   // back above: report the first stretch
        }
        return first is { } f ? new MinimumDip(f, lowDate, low, minimum, account.BelowMinimumFee is > 0 ? account.BelowMinimumFee : null) : null;
    }
}
