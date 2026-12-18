using MoneyWeb.Data.Models;

namespace MoneyWeb.Data.Services;

/// <summary>
/// Sinking funds filled check by check. A fund kept in an account no check lands in (savings, a second checking
/// account) is an envelope there: each check moves its share over on payday, and later checks catch up on a move that
/// was skipped. When the bill is paid from another account (kept in savings, paid from checking), the saved money moves
/// over a few days before the due date.
/// </summary>
public static class FundMoves
{
    /// <summary>The incomes the plan counts on.</summary>
    public static List<Income> Planned(IEnumerable<Income> incomes) =>
        incomes.Where(i => i.IsActive && i.IncludeInPlan).ToList();

    /// <summary>An account funds are filled in by payday moves: checking or savings that isn't a set-aside or
    /// reserve-here account (those plan their own way) and that no check lands in (a check can't move to its own
    /// account). Needs at least one check landing somewhere to move from.</summary>
    public static bool IsPoolAccount(BankAccount account, IReadOnlyCollection<Income> plannedIncomes) =>
        account.AccountType is AccountType.Checking or AccountType.Savings
        && !account.IsSetAsideAccount && !account.ReserveBigBillsHere
        && plannedIncomes.Any(i => i.BankAccountId is not null)
        && plannedIncomes.All(i => i.BankAccountId != account.Id);

    /// <summary>The fund is filled by payday moves into the account it's kept in (no monthly contributions).</summary>
    public static bool FilledByPaydayMoves(SinkingFund fund, BankAccount? keptIn, IReadOnlyCollection<Income> plannedIncomes) =>
        !fund.SaveInSetAsideAccount && keptIn is not null && fund.BankAccountId == keptIn.Id && IsPoolAccount(keptIn, plannedIncomes);

    /// <summary>Accounts holding funds filled by payday moves.</summary>
    public static HashSet<int> PoolAccountIds(IEnumerable<SinkingFund> funds, IEnumerable<BankAccount> accounts, IReadOnlyCollection<Income> plannedIncomes)
    {
        var byId = accounts.ToDictionary(a => a.Id);
        return funds.Where(f => f.BankAccountId is { } id && FilledByPaydayMoves(f, byId.GetValueOrDefault(id), plannedIncomes))
            .Select(f => f.BankAccountId!.Value).ToHashSet();
    }

    /// <summary>Whether a check the plan counts on comes before <paramref name="date"/> (a late one counts: it's still coming).</summary>
    public static bool CheckBefore(IEnumerable<Income> plannedIncomes, DateOnly date) =>
        plannedIncomes.Any(i => i.BankAccountId is not null && i.NextPaymentDate < date);

    /// <summary>When the fund's money is needed: the pay date of its bill once the bill is in (and not paid yet), else
    /// its due date.</summary>
    public static DateOnly NeededOn(SinkingFund fund, IEnumerable<BillOccurrence>? bills) =>
        (bills ?? []).Where(o => o.SinkingFundId == fund.Id && o.Status != BillOccurrenceStatus.Confirmed
                                 && Math.Abs(o.DueDate.DayNumber - fund.NextDueDate.DayNumber) <= 31)
            .Select(o => o.PlannedPayDate ?? o.DueDate).DefaultIfEmpty(fund.NextDueDate).Min();

    /// <summary>
    /// Money moved into an account on <paramref name="on"/>, split over the funds kept there: the soonest needed first,
    /// each up to what it still needs; anything beyond that goes to the soonest one. A fund whose money is needed that day
    /// or before is being paid already (from what it has, the rest by the paying account), so the move is for the others.
    /// </summary>
    public static List<(int FundId, decimal Amount)> Fill(IEnumerable<SinkingFund> funds, decimal amount, DateOnly on,
        IEnumerable<BillOccurrence>? bills = null)
    {
        var result = new List<(int, decimal)>();
        var all = funds.Select(f => (Fund: f, Needed: NeededOn(f, bills))).ToList();
        var later = all.Where(x => x.Needed > on).ToList();
        var ordered = (later.Count > 0 ? later : all).OrderBy(x => x.Needed).ThenBy(x => x.Fund.Id).Select(x => x.Fund).ToList();
        if (amount <= 0 || ordered.Count == 0) return result;
        var left = amount;
        foreach (var f in ordered)
        {
            var take = Math.Min(left, f.AmountNeeded);
            if (take <= 0) continue;
            result.Add((f.Id, take));
            left -= take;
            if (left <= 0) break;
        }
        if (left > 0)
        {
            var first = ordered[0].Id;
            var i = result.FindIndex(r => r.Item1 == first);
            if (i >= 0) result[i] = (first, result[i].Item2 + left);
            else result.Insert(0, (first, left));
        }
        return result;
    }

    public static string MoveOutDescription(string fundName, string toAccount) => $"Sinking Fund: {fundName} – move to {toAccount} to pay";
    public static string MoveInDescription(string fundName, string fromAccount) => $"Sinking Fund: {fundName} – moved from {fromAccount} to pay";

    /// <summary>The other side of a fund's pay move: same fund, same day, the opposite amount, in the other account.</summary>
    public static CashFlowTransaction? Pair(IEnumerable<CashFlowTransaction> fundRows, CashFlowTransaction t) =>
        fundRows.FirstOrDefault(p => p.Id != t.Id && p.Category == t.Category && p.BankAccountId != t.BankAccountId
                                     && p.TransactionDate == t.TransactionDate && p.Amount == -t.Amount);
}
