using MoneyWeb.Data.Models;

namespace MoneyWeb.Data.Services;

/// <summary>
/// The order of a day's cash-flow entries: money in first (income, deposits), then money out — auto-drafts (the date
/// is fixed), payments the user has already acted on (submitted, pending, given a date by hand), set-aside transfers,
/// and last whatever is only projected, which the user can still move.
/// </summary>
public static class CashFlowOrder
{
    public const int MoneyIn = 0, AutoDraft = 1, DirectPayment = 2, SetAside = 3, Projected = 4;

    public static int Rank(CashFlowTransaction t) =>
        t.Amount >= 0 ? MoneyIn
        : t.Category == TransactionCategory.SetAsideTransfer ? SetAside
        : t.IsAutoDraft ? AutoDraft
        : t.IsSubmitted || t.IsManualOverride ? DirectPayment
        : Projected;

    /// <summary>Sorts entries by date, then by <see cref="Rank"/>, then as entered.</summary>
    public static IOrderedEnumerable<CashFlowTransaction> InDayOrder(this IEnumerable<CashFlowTransaction> rows) =>
        rows.OrderBy(t => t.TransactionDate).ThenBy(Rank).ThenBy(t => t.Id);
}
