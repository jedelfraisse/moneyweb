using MoneyWeb.Data.Models;

namespace MoneyWeb.Data.Services;

/// <summary>What an account is for on the plan's timeline.</summary>
public enum TimelineRole
{
    /// <summary>Where checks land and spending happens (checking).</summary>
    Spending,
    /// <summary>A set-aside account: every dollar in it is in a bill's envelope.</summary>
    SetAside,
    /// <summary>Savings: where money nothing needs (the overage) goes.</summary>
    Savings
}

/// <param name="InFunds">Money in the account that sinking funds have saved: not the account's own to move.</param>
public record TimelineAccount(int Id, string Name, TimelineRole Role, decimal Balance, decimal KeepAtLeast, decimal InFunds = 0);

/// <summary>One line of the timeline: a cash-flow entry, or the period's spending money.</summary>
/// <param name="Had">For money going out: what the account had for it (above its minimum) just before.</param>
/// <param name="Short">For money going out: how much of it the account doesn't have (0 when covered).</param>
/// <param name="IsSpending">The Spending envelope for the period: assumed spent by the next check.</param>
public record TimelineRow(DateOnly Date, int AccountId, string Description, decimal Amount, TransactionCategory? Category,
    bool IsAuto, bool IsPastDue, IReadOnlyDictionary<int, decimal> BalancesAfter, decimal Had = 0, decimal Short = 0,
    bool IsSpending = false)
{
    public bool IsOut => Amount < 0;
    public bool IsTransfer => Category is TransactionCategory.SetAsideTransfer;

    /// <summary>A transfer you made or scheduled between your own accounts (each side shows on its own day).</summary>
    public bool IsMove => Category is TransactionCategory.Transfer;
}

/// <summary>Now until the first check, or one check until the next.</summary>
/// <param name="Checks">The checks that start the period (none for Now).</param>
/// <param name="CheckRows">The checks themselves and the payday moves to set-aside accounts.</param>
/// <param name="Rows">What goes out (and anything else that happens) until the next check, ending with the spending money.</param>
public record TimelinePeriod(DateOnly Start, DateOnly? NextCheck, IReadOnlyList<PaycheckAllocation> Checks,
    IReadOnlyDictionary<int, decimal> Opening, IReadOnlyList<TimelineRow> CheckRows, IReadOnlyDictionary<int, decimal> AfterCheck,
    IReadOnlyList<TimelineRow> Rows, IReadOnlyDictionary<int, decimal> Closing, decimal Spending)
{
    public bool IsNow => Checks.Count == 0;
    public decimal Short => CheckRows.Concat(Rows).Sum(r => r.Short);
}

/// <summary>A bill's envelope in a set-aside account: its next payment, what's in the envelope now, and what it will
/// have on the due date once the payday moves before it are in.</summary>
/// <param name="IsFund">A sinking fund: HasNow is what's saved, ByDueDate adds the contributions and payday moves
/// scheduled before the due date. Due is when the money is needed: its bill's pay date once the bill is in.</param>
/// <param name="PayFromAccountId">For a fund: the account the bill is paid from.</param>
/// <param name="Note">For a fund short with no check left before it: whether the paying account can cover the rest.</param>
public record Envelope(int AccountId, string Name, DateOnly Due, decimal Amount, decimal HasNow, decimal ByDueDate, bool IsFund = false,
    int? PayFromAccountId = null, string? Note = null, bool NoteIsWarning = false)
{
    public decimal Short => Math.Max(0, Amount - ByDueDate);
    public decimal ToFillNow => Math.Max(0, Amount - HasNow);
}

/// <summary>A move the plan suggests for money in checking nothing needs.</summary>
public record SuggestedMove(int FromAccountId, int ToAccountId, decimal Amount, string Reason);

/// <summary>
/// The plan as a timeline: the money in each account now and how it's split (bills before the next check, the
/// Spending envelope, the minimum to keep, the overage nobody needs), each set-aside account's envelopes, and then
/// check by check what comes in, what moves, and what goes out, with every account's balance after each line.
/// Shortfalls land on the bill that causes them.
/// </summary>
public class PlanTimeline
{
    public DateOnly Today { get; init; }
    public IReadOnlyList<TimelineAccount> Accounts { get; init; } = [];
    public IReadOnlyList<TimelinePeriod> Periods { get; init; } = [];
    public IReadOnlyList<Envelope> Envelopes { get; init; } = [];

    /// <summary>The checking account the Now numbers are about: where the next check lands.</summary>
    public int? SpendingAccountId { get; init; }

    /// <summary>Going out of the spending account before the next check (overdue entries included).</summary>
    public decimal HeldForBills { get; init; }

    /// <summary>The Spending envelope until the next check.</summary>
    public decimal SpendingNow { get; init; }

    /// <summary>Money in the spending account that nothing in the timeline needs, even after every period's spending
    /// money is spent and its minimum kept: the lowest it gets, above the minimum.</summary>
    public decimal Overage { get; init; }

    /// <summary>What to do with the overage: fill envelopes that would be short first, then savings.</summary>
    public IReadOnlyList<SuggestedMove> Suggestions { get; init; } = [];

    public TimelineAccount? Account(int id) => Accounts.FirstOrDefault(a => a.Id == id);

    /// <summary>A check's spending money: its share of the spending budget when one is set (what's left beyond it is
    /// overage). Without a budget, what the plan leaves of it, capped by what cash flow allows, without the money
    /// brought over from the balance (that isn't spending money; what nothing needs is the overage).</summary>
    public static decimal OwnSpending(PaycheckAllocation a) => a.SpendingShare > 0
        ? a.SpendingShare
        : Math.Max(0, Math.Min(a.Spendable, a.SafeToSpend - a.BroughtOver));

    /// <summary>Sinking funds as envelopes (see <see cref="FundsAsEnvelopes"/>).</summary>
    public IReadOnlyList<Envelope> FundEnvelopes { get; init; } = [];

    /// <summary>Sinking funds as envelopes: what's saved, and what it will be by the time the money is needed — with the
    /// contributions (pending in cash flow) scheduled before then, or for a fund filled check by check, the payday moves
    /// into its account, shared over the funds there soonest due first.</summary>
    /// <param name="pending">Pending contributions, and payday moves (set-aside transfers) into fund accounts.</param>
    /// <param name="poolAccountIds">Accounts whose funds are filled by payday moves.</param>
    /// <param name="bills">Fund bills that have come in: a bill still to pay sets when the money is needed.</param>
    public static List<Envelope> FundsAsEnvelopes(IEnumerable<SinkingFund> funds, IEnumerable<CashFlowTransaction> pending,
        IReadOnlySet<int>? poolAccountIds = null, IEnumerable<BillOccurrence>? bills = null)
    {
        var list = funds.Where(f => f.IsActive && f.TargetAmount > 0).ToList();
        var rows = pending.ToList();
        var billList = (bills ?? []).ToList();

        DateOnly NeededOn(SinkingFund f) => FundMoves.NeededOn(f, billList);

        var coming = new Dictionary<int, decimal>();
        foreach (var pool in list.Where(f => f.BankAccountId is { } id && poolAccountIds?.Contains(id) == true && !f.SaveInSetAsideAccount)
                     .GroupBy(f => f.BankAccountId!.Value))
        {
            var ordered = pool.OrderBy(NeededOn).ThenBy(f => f.Id).ToList();
            foreach (var move in rows.Where(t => t.Category == TransactionCategory.SetAsideTransfer && t.Amount > 0 && t.BankAccountId == pool.Key)
                         .OrderBy(t => t.TransactionDate))
            {
                var left = move.Amount;
                foreach (var f in ordered.Where(f => NeededOn(f) > move.TransactionDate))   // a move that day is too late for it
                {
                    var take = Math.Min(left, Math.Max(0, f.TargetAmount - f.CurrentSaved - coming.GetValueOrDefault(f.Id)));
                    coming[f.Id] = coming.GetValueOrDefault(f.Id) + take;
                    left -= take;
                    if (left <= 0) break;
                }
            }
        }

        return list.Select(f =>
            {
                var due = NeededOn(f);
                var more = coming.GetValueOrDefault(f.Id) + rows.Where(t => t.Category == TransactionCategory.SinkingFundContribution && t.ReferenceId == f.Id
                                                                           && t.Amount > 0 && t.TransactionDate <= due).Sum(t => t.Amount);
                return new Envelope(f.BankAccountId ?? 0, f.Name, due, f.TargetAmount, Math.Min(f.CurrentSaved, f.TargetAmount),
                    Math.Min(f.TargetAmount, f.CurrentSaved + more), IsFund: true, PayFromAccountId: f.PayingAccountId);
            })
            .OrderBy(e => e.Due).ToList();
    }

    /// <summary>Builds the timeline from the accounts' pending cash flow and the paycheck plan.</summary>
    /// <param name="pending">Pending cash-flow entries of the accounts, overdue ones included. Excluded incomes and
    /// one-off checks should already be left out (nothing counts on them).</param>
    public static PlanTimeline Build(DateOnly today, DateOnly to, IReadOnlyList<TimelineAccount> accounts,
        IEnumerable<CashFlowTransaction> pending, PaycheckPlan plan, IReadOnlyList<Envelope>? fundEnvelopes = null)
    {
        if (accounts.Count == 0) return new PlanTimeline { Today = today };
        var ids = accounts.Select(a => a.Id).ToHashSet();
        var keep = accounts.ToDictionary(a => a.Id, a => a.KeepAtLeast);
        var running = accounts.ToDictionary(a => a.Id, a => a.Balance);

        static DateOnly On(CashFlowTransaction t, DateOnly today) => t.TransactionDate < today ? today : t.TransactionDate;
        var entries = pending
            .Where(t => t.IsProjected && ids.Contains(t.BankAccountId) && t.TransactionDate <= to)
            .OrderBy(t => On(t, today)).ThenBy(t => t.Category == TransactionCategory.Income ? 0 : t.Category == TransactionCategory.SetAsideTransfer ? 1 : 2)
            .ThenByDescending(t => t.Amount).ThenBy(t => t.Id)
            .ToList();

        // Checks the plan counts on, by the day they land (a late one counts as today's).
        var checks = plan.Paychecks.Where(a => !a.Paycheck.IsOneTime)
            .GroupBy(a => a.Paycheck.Date < today ? today : a.Paycheck.Date)
            .OrderBy(g => g.Key)
            .Select(g => (Date: g.Key, Allocations: g.ToList()))
            .Where(g => g.Date <= to)
            .ToList();

        // The spending account: where the next check lands, else the first checking account.
        var spendingId = checks.SelectMany(c => c.Allocations).Select(a => a.Paycheck.BankAccountId).FirstOrDefault(id => id is not null && ids.Contains(id.Value))
                         ?? accounts.FirstOrDefault(a => a.Role == TimelineRole.Spending)?.Id;

        TimelineRow Apply(CashFlowTransaction t)
        {
            var before = running[t.BankAccountId];
            running[t.BankAccountId] = before + t.Amount;
            decimal had = 0, shortBy = 0;
            if (t.Amount < 0 && t.Category != TransactionCategory.SetAsideTransfer)
            {
                had = Math.Max(0, before - keep[t.BankAccountId]);
                shortBy = Math.Max(0, -t.Amount - had);
            }
            return new TimelineRow(On(t, today), t.BankAccountId, t.Description, t.Amount, t.Category, t.IsAutoDraft,
                t.TransactionDate < today, new Dictionary<int, decimal>(running), had, shortBy);
        }

        TimelineRow SpendRow(DateOnly date, int accountId, decimal amount)
        {
            running[accountId] -= amount;
            return new TimelineRow(date, accountId, "Spending money (gas, groceries and the rest)", -amount, null, false, false,
                new Dictionary<int, decimal>(running), IsSpending: true);
        }

        // ── Now: until the first check ──
        var firstCheck = checks.Count > 0 ? checks[0].Date : (DateOnly?)null;
        var nowEnd = firstCheck ?? to.AddDays(1);
        var opening = new Dictionary<int, decimal>(running);
        var nowRows = entries.Where(t => On(t, today) < nowEnd).Select(Apply).ToList();
        var heldForBills = spendingId is { } sid ? -nowRows.Where(r => r.AccountId == sid).Sum(r => r.Amount) : 0;
        heldForBills = Math.Max(0, heldForBills);

        // The Spending envelope until the next check: a typical check's spending money for the days left, as far as
        // there's money for it. Money brought over isn't spending money: what nothing needs is the overage.
        var perCheck = plan.Paychecks.Where(a => !a.Paycheck.IsFree).Select(OwnSpending).Where(x => x > 0).DefaultIfEmpty(0).Average();
        var gaps = checks.Zip(checks.Skip(1), (a, b) => b.Date.DayNumber - a.Date.DayNumber).Where(d => d > 0).ToList();
        var periodDays = gaps.Count > 0 ? (decimal)gaps.Average() : 14m;
        var daysLeft = Math.Max(0, nowEnd.DayNumber - today.DayNumber);
        var spendingNow = spendingId is { } s0
            ? Math.Round(Math.Clamp(Math.Min(perCheck * Math.Min(1m, daysLeft / periodDays), running[s0] - keep[s0]), 0, decimal.MaxValue), 2)
            : 0;
        if (spendingNow > 0) nowRows.Add(SpendRow(nowEnd.AddDays(-1) < today ? today : nowEnd.AddDays(-1), spendingId!.Value, spendingNow));

        var periods = new List<TimelinePeriod>
        {
            new(today, firstCheck, [], opening, [], opening, nowRows, new Dictionary<int, decimal>(running), spendingNow)
        };

        // ── Each check until the next ──
        for (var i = 0; i < checks.Count; i++)
        {
            var (date, allocations) = checks[i];
            var next = i + 1 < checks.Count ? checks[i + 1].Date : (DateOnly?)null;
            var end = next ?? to.AddDays(1);
            var start = new Dictionary<int, decimal>(running);
            var onPayday = entries.Where(t => On(t, today) == date).ToList();
            var checkRows = onPayday.Where(t => t.Category is TransactionCategory.Income or TransactionCategory.SetAsideTransfer).Select(Apply).ToList();
            var afterCheck = new Dictionary<int, decimal>(running);
            var rows = onPayday.Where(t => t.Category is not (TransactionCategory.Income or TransactionCategory.SetAsideTransfer))
                .Concat(entries.Where(t => On(t, today) > date && On(t, today) < end))
                .Select(Apply).ToList();
            // Each check's spending money, from the account it lands in, spent by the next check.
            decimal spending = 0;
            // With a spending budget, its envelope lives in the budget's account; otherwise in the account the check lands in.
            var byAccount = allocations.Where(a => !a.Paycheck.IsFree)
                .SelectMany(a => a.SpendingShare > 0
                    ? a.Lines.Where(l => l.Obligation.Kind == ObligationKind.Spending).Select(l => (Account: (int?)l.Obligation.SourceId, l.Amount))
                    : [(a.Paycheck.BankAccountId, OwnSpending(a))])
                .Where(x => x.Account is { } b && ids.Contains(b))
                .GroupBy(x => x.Account!.Value);
            foreach (var g in byAccount)
            {
                var amount = Math.Round(Math.Max(0, g.Sum(x => x.Amount)), 2);
                if (amount <= 0) continue;
                rows.Add(SpendRow(end.AddDays(-1), g.Key, amount));
                spending += amount;
            }
            periods.Add(new TimelinePeriod(date, next, allocations, start, checkRows, afterCheck, rows,
                new Dictionary<int, decimal>(running), spending));
        }

        // ── Envelopes: each set-aside bill's next payment, filled from the account in due-date order ──
        var envelopes = new List<Envelope>();
        foreach (var account in accounts.Where(a => a.Role == TimelineRole.SetAside))
        {
            var nowLeft = account.Balance - account.KeepAtLeast;
            var seen = new HashSet<string>();
            foreach (var r in periods.SelectMany(p => p.CheckRows.Concat(p.Rows))
                         .Where(r => r.AccountId == account.Id && r.IsOut && !r.IsTransfer && !r.IsMove && !r.IsSpending))
            {
                var amount = -r.Amount;
                var hasNow = Math.Clamp(nowLeft, 0, amount);
                nowLeft -= amount;
                if (seen.Add(r.Description))
                    envelopes.Add(new Envelope(account.Id, r.Description, r.Date, amount, hasNow, Math.Min(amount, r.Had)));
            }
        }

        // ── Overage: the lowest the spending account gets, above its minimum, after all the spending money ──
        decimal overage = 0;
        var suggestions = new List<SuggestedMove>();
        if (spendingId is { } spend)
        {
            var low = periods.SelectMany(p => p.CheckRows.Concat(p.Rows))
                .Select(r => r.BalancesAfter[spend]).Append(opening[spend]).Append(running[spend]).Min();
            overage = Math.Round(Math.Max(0, low - keep[spend]), 2);

            // Fill what the set-aside accounts would be short (their deepest dip below the minimum), then savings.
            var left = overage;
            foreach (var account in accounts.Where(a => a.Role == TimelineRole.SetAside))
            {
                var dips = periods.SelectMany(p => p.CheckRows.Concat(p.Rows)).Select(r => r.BalancesAfter[account.Id] - account.KeepAtLeast);
                var need = Math.Max(0, -dips.Append(account.Balance - account.KeepAtLeast).Min());
                var firstShort = periods.SelectMany(p => p.CheckRows.Concat(p.Rows)).FirstOrDefault(r => r.AccountId == account.Id && r.Short > 0);
                var amount = Math.Min(left, Math.Ceiling(need));
                if (amount <= 0 || firstShort is null) continue;
                suggestions.Add(new SuggestedMove(spend, account.Id, amount,
                    $"{account.Name} comes up {need:C} short, first for {firstShort.Description} on {firstShort.Date:MMM d}"));
                left -= amount;
            }
            // Savings never pays bills: it's brought up to its minimum (as it is today), and the rest goes to the first one.
            foreach (var account in accounts.Where(a => a.Role == TimelineRole.Savings))
            {
                var under = Math.Max(0, account.KeepAtLeast - (account.Balance - account.InFunds));
                var amount = Math.Min(Math.Floor(left), Math.Ceiling(under));
                if (amount <= 0) continue;
                suggestions.Add(new SuggestedMove(spend, account.Id, amount,
                    $"Brings {account.Name} up to its {account.KeepAtLeast:C} minimum ({under:C} under)"));
                left -= amount;
            }
            var savings = accounts.FirstOrDefault(a => a.Role == TimelineRole.Savings);
            var toSavings = Math.Floor(left);
            if (savings is not null && toSavings > 0)
                suggestions.Add(new SuggestedMove(spend, savings.Id, toSavings,
                    $"Nothing through {to:MMM d} needs it, and checking still keeps its {keep[spend]:C} minimum"));

            // Checking dips below its minimum: savings covers it (savings backs up checking; it doesn't pay bills).
            var lowRow = periods.SelectMany(p => p.CheckRows.Concat(p.Rows)).Where(r => r.BalancesAfter[spend] < keep[spend])
                .OrderBy(r => r.BalancesAfter[spend]).FirstOrDefault();
            if (lowRow is not null)
            {
                var deficit = keep[spend] - lowRow.BalancesAfter[spend];
                foreach (var account in accounts.Where(a => a.Role == TimelineRole.Savings))
                {
                    var spare = Math.Max(0, account.Balance - account.InFunds - account.KeepAtLeast);
                    var amount = Math.Min(spare, Math.Ceiling(deficit));
                    if (amount <= 0) continue;
                    suggestions.Add(new SuggestedMove(account.Id, spend, amount,
                        $"{accounts.First(a => a.Id == spend).Name} drops to {lowRow.BalancesAfter[spend]:C} on {lowRow.Date:MMM d}, under its {keep[spend]:C} minimum"));
                    deficit -= amount;
                    if (deficit <= 0) break;
                }
            }
        }

        // ── Funds short with no check left before the money is needed: can the paying account cover the rest? ──
        var funds = (fundEnvelopes ?? []).Select(e =>
        {
            if (e.Short <= 0 || e.PayFromAccountId is not { } payId || !ids.Contains(payId) || checks.Any(c => c.Date < e.Due)) return e;
            var name = accounts.First(a => a.Id == payId).Name;
            var low = periods.SelectMany(p => p.CheckRows.Concat(p.Rows)).Where(r => r.Date <= e.Due)
                .Select(r => r.BalancesAfter[payId]).Append(opening[payId]).Min();
            return low >= keep[payId]
                ? e with { Note = $"No check comes before it: pay the {e.Short:C} it's short from {name}. It can cover it and still keep its {keep[payId]:C} minimum." }
                : e with { Note = $"No check comes before it, and {name} can't cover the {e.Short:C} it's short: it drops to {low:C} by then.", NoteIsWarning = true };
        }).ToList();

        return new PlanTimeline
        {
            Today = today,
            Accounts = accounts,
            Periods = periods,
            Envelopes = envelopes,
            SpendingAccountId = spendingId,
            HeldForBills = heldForBills,
            SpendingNow = spendingNow,
            Overage = overage,
            Suggestions = suggestions,
            FundEnvelopes = funds
        };
    }
}
