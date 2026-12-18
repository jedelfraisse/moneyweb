using MoneyWeb.Data.Models;

namespace MoneyWeb.Data.Services;

/// <summary>
/// The order of a day's cash-flow entries: money in first, largest first, each paycheck followed by what comes out of
/// it (its set-aside transfer and the debts paid per paycheck from it); then the other money out — set-aside
/// transfers, auto-drafts (the date is fixed), payments the user has already acted on (submitted, pending, given a
/// date by hand), and last whatever is only projected, which the user can still move.
/// </summary>
public static class CashFlowOrder
{
    public const int MoneyIn = 0, SetAside = 1, AutoDraft = 2, DirectPayment = 3, Projected = 4;

    public static int Rank(CashFlowTransaction t) =>
        t.Amount >= 0 ? MoneyIn
        : t.Category == TransactionCategory.SetAsideTransfer ? SetAside
        : t.IsAutoDraft ? AutoDraft
        : t.IsSubmitted || t.IsManualOverride ? DirectPayment
        : Projected;

    /// <summary>The income whose paycheck pays this entry: a set-aside transfer's income, or for a debt paid per
    /// paycheck, that paycheck's income (<paramref name="perPaycheckDebts"/> maps debt id to income id).</summary>
    public static int? PaycheckOf(CashFlowTransaction t, IReadOnlyDictionary<int, int>? perPaycheckDebts) =>
        t.Amount >= 0 ? null
        : t.Category == TransactionCategory.SetAsideTransfer ? t.ReferenceId
        : t.Category == TransactionCategory.DebtPayment && t.ReferenceId is { } debtId
          && perPaycheckDebts is not null && perPaycheckDebts.TryGetValue(debtId, out var incomeId) ? incomeId
        : null;

    /// <summary>Sorts entries by date, then as described on the class. <see cref="DayEntry.UnderPaycheck"/> marks
    /// money out placed right under the paycheck it comes from; <see cref="DayEntry.LeadsDay"/> marks money in and
    /// those, the part of the day that comes before everything else.</summary>
    public static List<DayEntry> InDayGroups(this IEnumerable<CashFlowTransaction> rows,
        IReadOnlyDictionary<int, int>? perPaycheckDebts = null)
    {
        var result = new List<DayEntry>();
        foreach (var day in rows.GroupBy(t => t.TransactionDate).OrderBy(g => g.Key))
        {
            var moneyIn = day.Where(t => t.Amount >= 0).OrderByDescending(t => t.Amount).ThenBy(t => t.Id).ToList();
            var moneyOut = day.Where(t => t.Amount < 0).OrderBy(Rank).ThenBy(t => t.Id).ToList();
            var placed = new HashSet<CashFlowTransaction>();
            var claimed = new HashSet<int>();
            foreach (var income in moneyIn)
            {
                result.Add(new DayEntry(income, LeadsDay: true, UnderPaycheck: false));
                // A paycheck (not a one-off check) takes what's paid from it that day; the first one for an income does.
                if (income.Category != TransactionCategory.Income || income.IsOneOffCheck
                    || income.ReferenceId is not { } incomeId || !claimed.Add(incomeId))
                    continue;
                foreach (var t in moneyOut.Where(t => PaycheckOf(t, perPaycheckDebts) == incomeId))
                {
                    placed.Add(t);
                    result.Add(new DayEntry(t, LeadsDay: true, UnderPaycheck: true));
                }
            }
            result.AddRange(moneyOut.Where(t => !placed.Contains(t)).Select(t => new DayEntry(t, false, false)));
        }
        return result;
    }

    /// <summary>Sorts entries by date, then as described on the class.</summary>
    public static IEnumerable<CashFlowTransaction> InDayOrder(this IEnumerable<CashFlowTransaction> rows,
        IReadOnlyDictionary<int, int>? perPaycheckDebts = null) =>
        rows.InDayGroups(perPaycheckDebts).Select(e => e.Tx);

    public readonly record struct DayEntry(CashFlowTransaction Tx, bool LeadsDay, bool UnderPaycheck);
}
