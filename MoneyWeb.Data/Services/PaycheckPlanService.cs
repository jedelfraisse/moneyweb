using MoneyWeb.Data.Models;
using MoneyWeb.Data.Repositories.Interfaces;

namespace MoneyWeb.Data.Services;

public enum ObligationKind { Bill, Debt, SinkingFund, CardPayoff }

/// <summary>Whether a paycheck pays its share of an obligation now, or sets the share aside for the due date.</summary>
public enum PlanAction { PayNow, SetAside }

/// <summary>Something income has to cover every month: a bill, a debt payment, a sinking-fund contribution, or the
/// payoff of a bill charged to a card.</summary>
public record Obligation(ObligationKind Kind, int SourceId, string Name, decimal Monthly, PlanAction Action, DateOnly? NextDue);

/// <summary>One expected paycheck. An extra paycheck is one beyond the regular count for its month (a bi-weekly
/// third, a weekly fifth): the plan doesn't count on it, so all of it is free for debt or a buffer.</summary>
public record Paycheck(DateOnly Date, string IncomeName, decimal Amount, bool IsExtra);

public record PlanLine(Obligation Obligation, decimal Amount);

/// <param name="CashLimit">Most cash flow allows spending from this paycheck: the lowest projected checking/savings
/// total from its payday until the paycheck after the next one (never below zero). Null when there are no accounts.</param>
/// <param name="LowPointDate">When that lowest balance happens.</param>
/// <param name="LowPointBalance">The lowest projected balance itself, after earlier paychecks' spending (can be negative).</param>
/// <param name="EarlierSpending">What earlier paychecks' cards say can be spent; assumed spent when checking this one,
/// so every card's amount can be spent together.</param>
public record PaycheckAllocation(Paycheck Paycheck, decimal ShareOfMonth, IReadOnlyList<PlanLine> Lines,
    decimal? CashLimit = null, DateOnly? LowPointDate = null, decimal? LowPointBalance = null, decimal EarlierSpending = 0)
{
    public decimal PayNowTotal => Lines.Where(l => l.Obligation.Action == PlanAction.PayNow).Sum(l => l.Amount);
    public decimal SetAsideTotal => Lines.Where(l => l.Obligation.Action == PlanAction.SetAside).Sum(l => l.Amount);

    /// <summary>What the plan leaves of the paycheck after its share of every bill and debt — once set-asides have
    /// built up. For gas, groceries and the rest.</summary>
    public decimal SafeToSpend => Paycheck.Amount - PayNowTotal - SetAsideTotal;

    /// <summary>What can actually be spent from this paycheck now: the plan's amount, capped by what cash flow allows
    /// (bills coming out before later paychecks may need part or all of it while set-asides are still building up).</summary>
    public decimal Spendable => CashLimit is { } cash && cash < SafeToSpend ? cash : SafeToSpend;

    /// <summary>How much of the plan's safe-to-spend has to be held back for the bills cash flow shows coming.</summary>
    public decimal HeldBack => Math.Max(0, SafeToSpend - Spendable);
}

/// <summary>A pending cash-flow entry on a checking/savings account.</summary>
public record CashLine(DateOnly Date, string Account, string Description, decimal Amount, TransactionCategory Category);

public class PaycheckPlan
{
    public DateOnly Today { get; init; }

    /// <summary>Monthly income the plan counts on: each included source × its regular paychecks per month (extra ones excluded).</summary>
    public decimal PlannedMonthlyIncome { get; init; }
    public IReadOnlyList<Obligation> Obligations { get; init; } = [];
    public decimal MonthlyObligations => Obligations.Sum(o => o.Monthly);

    /// <summary>Planned income minus obligations; negative when bills and debts are more than income.</summary>
    public decimal MonthlyLeftOver => PlannedMonthlyIncome - MonthlyObligations;
    public decimal MonthlyShortfall => Math.Max(0, -MonthlyLeftOver);

    public IReadOnlyList<PaycheckAllocation> Paychecks { get; init; } = [];

    /// <summary>Suggested home for extra money: the debt with the highest rate that takes principal-only payments.</summary>
    public Debt? ExtraPrincipalTarget { get; init; }

    public DateOnly? NextPayday { get; init; }

    /// <summary>
    /// The most that can be spent today without any checking/savings balance total dipping below zero before the
    /// paycheck after next, given everything in cash flow (pending bills, payments and income). Null with no accounts.
    /// </summary>
    public decimal? SafeToSpendNow { get; init; }
    public DateOnly? SafeToSpendThrough { get; init; }
    public bool HasMortgage { get; init; }

    /// <summary>Bills, debt payments and other money still to come out of checking/savings, from today through
    /// <see cref="SafeToSpendThrough"/> (transfers into savings left out). Overdue ones are dated before today.</summary>
    public IReadOnlyList<CashLine> StillToComeOut { get; init; } = [];
    public decimal StillToComeOutTotal => -StillToComeOut.Sum(l => l.Amount);

    /// <summary>Entries dated before today that are still pending. If they've already happened, clearing them makes
    /// "safe to spend" accurate; left in place, they count as still to come.</summary>
    public IReadOnlyList<CashLine> PendingFromBeforeToday { get; init; } = [];
}

public interface IPaycheckPlanService
{
    Task<PaycheckPlan> GetAsync(int userId, DateOnly today);
}

/// <summary>
/// Spreads every monthly obligation across paychecks in proportion to each paycheck's size (paycheck ÷ planned monthly
/// income), so no single paycheck carries a big bill like the mortgage. Items that accept partial payments are paid a
/// share now; the rest have a share set aside and are paid in full on the due date. What's left is safe to spend.
/// </summary>
public class PaycheckPlanService(
    IIncomeRepository incomeRepo,
    IBillRepository billRepo,
    IDebtRepository debtRepo,
    IDebtGroupRepository groupRepo,
    ISinkingFundRepository fundRepo,
    IBankAccountRepository accountRepo,
    ICashFlowRepository cfRepo,
    DebtPayoffService payoff) : IPaycheckPlanService
{
    private const int HorizonDays = 62;

    public async Task<PaycheckPlan> GetAsync(int userId, DateOnly today)
    {
        var allIncomes = (await incomeRepo.GetAllAsync(userId, activeOnly: true)).ToList();
        var incomes = allIncomes.Where(i => i.IncludeInPlan).ToList();
        var excludedIncomeIds = allIncomes.Where(i => !i.IncludeInPlan).Select(i => i.Id).ToHashSet();
        var debts = (await debtRepo.GetAllAsync(userId, activeOnly: true)).ToList();
        var groups = (await groupRepo.GetAllAsync(userId)).ToList();
        var bills = (await billRepo.GetAllAsync(userId, activeOnly: true)).ToList();
        var funds = (await fundRepo.GetAllAsync(userId, activeOnly: true)).ToList();

        var obligations = BuildObligations(today, bills, debts, groups, funds);
        var paychecks = Paychecks(incomes, today, today.AddDays(HorizonDays));
        var planned = PlannedMonthlyIncome(incomes);
        var allocations = Allocate(paychecks, obligations, planned);

        var nextPayday = paychecks.Where(p => p.Date >= today).Select(p => (DateOnly?)p.Date).FirstOrDefault();
        // Today through the day before the paycheck after next: what today's money has to carry.
        var through = WindowEnd(paychecks, today, today);

        var cash = await LoadCashAsync(userId, today, today.AddDays(HorizonDays), excludedIncomeIds);
        decimal? safeNow = null;
        if (cash.HasAccounts)
        {
            safeNow = cash.Timeline.Lowest(today, through).Balance;
            allocations = ApplyCashLimits(allocations, paychecks, cash.Timeline, today);
        }

        return new PaycheckPlan
        {
            Today = today,
            PlannedMonthlyIncome = planned,
            Obligations = obligations.OrderByDescending(o => o.Monthly).ToList(),
            Paychecks = allocations,
            ExtraPrincipalTarget = debts
                .Where(d => d.Balance > 0 && d.AcceptsExtraPrincipal)
                .OrderByDescending(d => d.EffectiveInterestRate(today)).ThenByDescending(d => d.InterestRate).ThenBy(d => d.Balance)
                .FirstOrDefault(),
            NextPayday = nextPayday,
            SafeToSpendNow = safeNow,
            SafeToSpendThrough = cash.HasAccounts ? through : null,
            HasMortgage = debts.Any(d => d.DebtType == DebtType.Mortgage && d.Balance > 0),
            StillToComeOut = cash.Lines
                .Where(l => l.Amount < 0 && l.Date <= through && l.Category != TransactionCategory.SinkingFundContribution)
                .OrderBy(l => l.Date).ThenBy(l => l.Description).ToList(),
            PendingFromBeforeToday = cash.Lines.Where(l => l.Date < today).OrderBy(l => l.Date).ToList()
        };
    }

    public List<Obligation> BuildObligations(
        DateOnly today, IEnumerable<Bill> bills, IReadOnlyList<Debt> debts, IEnumerable<DebtGroup> groups, IEnumerable<SinkingFund> funds)
    {
        var result = new List<Obligation>();
        var debtById = debts.ToDictionary(d => d.Id);

        foreach (var bill in bills.Where(b => b.Amount > 0))
        {
            if (bill.DebtId is { } cardId)
            {
                // Charged to a card: paid from the bank on the card's due date when the card pays off its charges.
                // Charges carried on the card are covered by the card's own payment instead.
                if (debtById.TryGetValue(cardId, out var card) && card.PayOffChargesMonthly)
                    result.Add(new Obligation(ObligationKind.CardPayoff, bill.Id, $"{bill.Name} (via {card.Name})", bill.MonthlyEquivalent,
                        PlanAction.SetAside, card.CardPaymentDateFor(bill.UpcomingDueDate(today))));
                continue;
            }
            result.Add(new Obligation(ObligationKind.Bill, bill.Id, bill.Name, bill.MonthlyEquivalent,
                bill.PaymentFlexibility == PaymentFlexibility.PartsEarly ? PlanAction.PayNow : PlanAction.SetAside,
                bill.UpcomingDueDate(today)));
        }

        // Debts: a group's strategy decides each debt's payment; ungrouped debts pay their minimum. Fees saved for by a
        // sinking fund are left out here — the fund's contribution is counted instead.
        var payments = new Dictionary<int, decimal>();
        foreach (var group in groups)
        {
            var groupDebts = debts.Where(d => d.GroupId == group.Id).ToList();
            if (groupDebts.Count == 0) continue;
            var plan = payoff.Calculate(groupDebts, group.MonthlyBudget).ForStrategy(group.Strategy);
            foreach (var d in groupDebts)
                payments[d.Id] = plan.NextPaymentAmounts.GetValueOrDefault(d.Id, d.MinimumPayment);
        }
        foreach (var debt in debts.Where(d => d.Balance > 0))
        {
            var monthly = payments.GetValueOrDefault(debt.Id, debt.MinimumPayment)
                          + debt.Fees.Where(f => f.IsActive && f.SinkingFundId is null).Sum(f => f.MonthlyEquivalent);
            if (monthly <= 0) continue;
            result.Add(new Obligation(ObligationKind.Debt, debt.Id, debt.Name, Math.Round(monthly, 2),
                debt.PaymentFlexibility == PaymentFlexibility.PartsEarly ? PlanAction.PayNow : PlanAction.SetAside,
                debt.NextPaymentDate));
        }

        // A sinking fund's contribution moves once a month in full, so like any full-amount item each paycheck sets
        // its share aside. Only items marked "can pay in parts, early" are paid a share now.
        foreach (var fund in funds.Where(f => f.EffectiveMonthlyContribution > 0))
            result.Add(new Obligation(ObligationKind.SinkingFund, fund.Id, fund.Name, Math.Round(fund.EffectiveMonthlyContribution, 2),
                PlanAction.SetAside, fund.NextDueDate));

        return result;
    }

    /// <summary>The day before the paycheck after the next one following <paramref name="payday"/> — the window a
    /// paycheck has to carry bills through (about a month out when fewer paychecks are known).</summary>
    public static DateOnly WindowEnd(IReadOnlyList<Paycheck> paychecks, DateOnly payday, DateOnly today)
    {
        var next = paychecks.Where(p => p.Date > payday).Select(p => (DateOnly?)p.Date).FirstOrDefault();
        var afterNext = next is { } n ? paychecks.Where(p => p.Date > n).Select(p => (DateOnly?)p.Date).FirstOrDefault() : null;
        var end = (afterNext ?? (payday < today ? today : payday).AddMonths(1)).AddDays(-1);
        return end < today ? today : end;
    }

    /// <summary>Paychecks the plan counts on per month: weekly 4, bi-weekly 2, semi-monthly 2, monthly 1.</summary>
    public static int PlannedPaychecksPerMonth(IncomeFrequency f) => f switch
    {
        IncomeFrequency.Weekly      => 4,
        IncomeFrequency.BiWeekly    => 2,
        IncomeFrequency.SemiMonthly => 2,
        _                           => 1
    };

    public static decimal PlannedMonthlyIncome(IEnumerable<Income> incomes) =>
        incomes.Sum(i => i.EstimatedAmount * PlannedPaychecksPerMonth(i.Frequency));

    /// <summary>A weekly or bi-weekly paycheck beyond the month's regular count — the 5th Friday, the 3rd bi-weekly payday.</summary>
    public static bool IsExtraPaycheck(IncomeFrequency f, DateOnly date) => f switch
    {
        IncomeFrequency.Weekly   => (date.Day - 1) / 7 + 1 > 4,
        IncomeFrequency.BiWeekly => (date.Day - 1) / 14 + 1 > 2,
        _                        => false
    };

    /// <summary>Expected paychecks from each source's next pay date (even if it's a little overdue) through <paramref name="to"/>.</summary>
    public static List<Paycheck> Paychecks(IEnumerable<Income> incomes, DateOnly today, DateOnly to)
    {
        var result = new List<Paycheck>();
        foreach (var income in incomes.Where(i => i.EstimatedAmount > 0))
        {
            var probe = new Income { NextPaymentDate = income.NextPaymentDate, Frequency = income.Frequency };
            for (var guard = 0; probe.NextPaymentDate <= to && guard < 400; guard++)
            {
                if (probe.NextPaymentDate >= today.AddDays(-31))
                    result.Add(new Paycheck(probe.NextPaymentDate, income.Name, income.EstimatedAmount,
                        IsExtraPaycheck(income.Frequency, probe.NextPaymentDate)));
                probe.NextPaymentDate = probe.AdvancePaymentDate();
            }
        }
        return result.OrderBy(p => p.Date).ThenBy(p => p.IncomeName).ToList();
    }

    public static List<PaycheckAllocation> Allocate(IEnumerable<Paycheck> paychecks, IReadOnlyList<Obligation> obligations, decimal plannedMonthlyIncome) =>
        paychecks.Select(p =>
        {
            var share = p.IsExtra || plannedMonthlyIncome <= 0 ? 0m : p.Amount / plannedMonthlyIncome;
            List<PlanLine> lines = share == 0 ? [] : obligations
                .Select(o => new PlanLine(o, Math.Round(o.Monthly * share, 2)))
                .Where(l => l.Amount > 0)
                .OrderBy(l => l.Obligation.Action).ThenBy(l => l.Obligation.NextDue ?? DateOnly.MaxValue).ThenBy(l => l.Obligation.Name)
                .ToList();
            return new PaycheckAllocation(p, share, lines);
        }).ToList();

    /// <summary>
    /// Caps each paycheck's safe-to-spend by cash flow, in date order, assuming every earlier paycheck's amount was
    /// spent on its payday. Each check covers its payday through the day before the paycheck after next, so together
    /// they cover every day: spending all the amounts shown never takes the balance below zero.
    /// </summary>
    public static List<PaycheckAllocation> ApplyCashLimits(
        IEnumerable<PaycheckAllocation> allocations, IReadOnlyList<Paycheck> paychecks, CashTimeline timeline, DateOnly today)
    {
        var result = new List<PaycheckAllocation>();
        var spent = 0m;
        foreach (var a in allocations.OrderBy(a => a.Paycheck.Date).ThenBy(a => a.Paycheck.IncomeName))
        {
            var from = a.Paycheck.Date < today ? today : a.Paycheck.Date;
            var (date, low) = timeline.Lowest(from, WindowEnd(paychecks, a.Paycheck.Date, today));
            var checkedAllocation = a with { CashLimit = Math.Max(0, low - spent), LowPointDate = date, LowPointBalance = low - spent, EarlierSpending = spent };
            spent += Math.Max(0, checkedAllocation.Spendable);
            result.Add(checkedAllocation);
        }
        return result;
    }

    private record CashData(bool HasAccounts, CashTimeline Timeline, List<CashLine> Lines);

    /// <summary>Checking/savings balances and their pending cash flow through <paramref name="to"/> — except income left
    /// out of the plan, which isn't counted on.</summary>
    private async Task<CashData> LoadCashAsync(int userId, DateOnly today, DateOnly to, HashSet<int> excludedIncomeIds)
    {
        var accounts = (await accountRepo.GetAllAsync(userId))
            .Where(a => a.AccountType is AccountType.Checking or AccountType.Savings).ToList();
        if (accounts.Count == 0) return new CashData(false, CashTimeline.Build(0, [], today, today), []);

        var lines = new List<CashLine>();
        foreach (var a in accounts)
            lines.AddRange((await cfRepo.GetForAccountAsync(a.Id, userId, today.AddYears(-5), to))
                .Where(t => !(t.Category == TransactionCategory.Income && t.ReferenceId is { } iid && excludedIncomeIds.Contains(iid)))
                .Select(t => new CashLine(t.TransactionDate, a.Name, t.Description, t.Amount, t.Category)));

        return new CashData(true, CashTimeline.Build(accounts.Sum(a => a.CurrentBalance), lines, today, to), lines);
    }
}

/// <summary>
/// Projected end-of-day checking/savings total for each day from today: current balances plus pending cash flow,
/// with entries dated before today applied today (they're still waiting to happen).
/// </summary>
public class CashTimeline
{
    private readonly SortedDictionary<DateOnly, decimal> _endOfDay = [];

    public static CashTimeline Build(decimal startingBalance, IEnumerable<CashLine> lines, DateOnly today, DateOnly to)
    {
        var timeline = new CashTimeline();
        var byDay = lines.GroupBy(l => l.Date < today ? today : l.Date).ToDictionary(g => g.Key, g => g.Sum(l => l.Amount));
        var running = startingBalance;
        for (var d = today; d <= to; d = d.AddDays(1))
        {
            running += byDay.GetValueOrDefault(d);
            timeline._endOfDay[d] = running;
        }
        return timeline;
    }

    /// <summary>The lowest end-of-day balance in [from, to], and the first day it happens.</summary>
    public (DateOnly Date, decimal Balance) Lowest(DateOnly from, DateOnly to)
    {
        var days = _endOfDay.Where(kv => kv.Key >= from && kv.Key <= to).ToList();
        if (days.Count == 0) return _endOfDay.Count == 0 ? (from, 0) : (_endOfDay.Last().Key, _endOfDay.Last().Value);
        var low = days.MinBy(kv => kv.Value);
        return (low.Key, low.Value);
    }
}
