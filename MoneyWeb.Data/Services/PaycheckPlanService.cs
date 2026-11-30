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

public record PaycheckAllocation(Paycheck Paycheck, decimal ShareOfMonth, IReadOnlyList<PlanLine> Lines)
{
    public decimal PayNowTotal => Lines.Where(l => l.Obligation.Action == PlanAction.PayNow).Sum(l => l.Amount);
    public decimal SetAsideTotal => Lines.Where(l => l.Obligation.Action == PlanAction.SetAside).Sum(l => l.Amount);

    /// <summary>What's left of the paycheck after its share of every bill and debt — for gas, groceries and the rest.</summary>
    public decimal SafeToSpend => Paycheck.Amount - PayNowTotal - SetAsideTotal;
}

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
        var paydayAfter = paychecks.Where(p => p.Date > (nextPayday ?? today)).Select(p => (DateOnly?)p.Date).FirstOrDefault();
        var through = (paydayAfter ?? today.AddMonths(1)).AddDays(-1);
        var (safeNow, hasAccounts) = await SafeToSpendAsync(userId, today, through, excludedIncomeIds);

        return new PaycheckPlan
        {
            Today = today,
            PlannedMonthlyIncome = planned,
            Obligations = obligations.OrderByDescending(o => o.Monthly).ToList(),
            Paychecks = allocations,
            ExtraPrincipalTarget = debts
                .Where(d => d.Balance > 0 && d.AcceptsExtraPrincipal)
                .OrderByDescending(d => d.EffectiveInterestRate(today)).ThenBy(d => d.Balance)
                .FirstOrDefault(),
            NextPayday = nextPayday,
            SafeToSpendNow = hasAccounts ? safeNow : null,
            SafeToSpendThrough = hasAccounts ? through : null,
            HasMortgage = debts.Any(d => d.DebtType == DebtType.Mortgage && d.Balance > 0)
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

        foreach (var fund in funds.Where(f => f.EffectiveMonthlyContribution > 0))
            result.Add(new Obligation(ObligationKind.SinkingFund, fund.Id, fund.Name, Math.Round(fund.EffectiveMonthlyContribution, 2),
                PlanAction.PayNow, fund.NextDueDate));

        return result;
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

    /// <summary>Lowest running checking/savings total from today through <paramref name="through"/>, with every pending
    /// cash-flow entry applied on its date (overdue ones today) — except income left out of the plan.</summary>
    private async Task<(decimal Safe, bool HasAccounts)> SafeToSpendAsync(int userId, DateOnly today, DateOnly through, HashSet<int> excludedIncomeIds)
    {
        var accounts = (await accountRepo.GetAllAsync(userId))
            .Where(a => a.AccountType is AccountType.Checking or AccountType.Savings).ToList();
        if (accounts.Count == 0) return (0, false);

        var pending = new List<CashFlowTransaction>();
        foreach (var a in accounts)
            pending.AddRange((await cfRepo.GetForAccountAsync(a.Id, userId, today.AddYears(-5), through))
                // Income left out of the plan isn't counted on here either.
                .Where(t => !(t.Category == TransactionCategory.Income && t.ReferenceId is { } iid && excludedIncomeIds.Contains(iid))));

        var running = accounts.Sum(a => a.CurrentBalance);
        running += pending.Where(t => t.TransactionDate <= today).Sum(t => t.Amount);
        var lowest = running;
        foreach (var day in pending.Where(t => t.TransactionDate > today).GroupBy(t => t.TransactionDate).OrderBy(g => g.Key))
        {
            running += day.Sum(t => t.Amount);
            lowest = Math.Min(lowest, running);
        }
        return (lowest, true);
    }
}
