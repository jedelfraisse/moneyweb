using MoneyWeb.Data.Models;
using MoneyWeb.Data.Services;

namespace MoneyWeb.Tests;

/// <summary>The plan as a timeline: balances check by check, shortfalls named by bill, envelopes, and the overage.</summary>
public class PlanTimelineTests
{
    private static readonly DateOnly Today = new(2026, 12, 18);
    private static readonly DateOnly To = Today.AddDays(62);
    private const int Checking = 1, Bills = 2, Savings = 3;

    private static List<TimelineAccount> Accounts(decimal checking, decimal bills = 0, decimal savings = 0,
        decimal keepChecking = 0, decimal keepBills = 0, decimal keepSavings = 0) =>
    [
        new(Checking, "Checking", TimelineRole.Spending, checking, keepChecking),
        new(Bills, "Bills", TimelineRole.SetAside, bills, keepBills),
        new(Savings, "Savings", TimelineRole.Savings, savings, keepSavings)
    ];

    private static int _id;
    private static CashFlowTransaction Entry(DateOnly date, int account, decimal amount, string description,
        TransactionCategory category = TransactionCategory.Bill, bool auto = false) =>
        new() { Id = ++_id, TransactionDate = date, BankAccountId = account, Amount = amount, Description = description, Category = category, IsAutoDraft = auto, IsProjected = true };

    /// <summary>A check with no bills of its own: all of it is spending money (minus what it brought over).</summary>
    private static PaycheckAllocation Check(DateOnly date, decimal amount, decimal broughtOver = 0) =>
        new(new Paycheck(date, "Job", amount, false, IncomeId: 1, BankAccountId: Checking), 0.5m, [], BroughtOver: broughtOver);

    private static PaycheckPlan Plan(params PaycheckAllocation[] checks) => new() { Today = Today, Paychecks = checks };

    [Fact]
    public void A_shortfall_lands_on_the_bill_that_causes_it()
    {
        var jan1 = new DateOnly(2027, 1, 1);
        var tl = PlanTimeline.Build(Today, To, Accounts(checking: 500, bills: 109.26m),
            [Entry(new(2026, 12, 22), Bills, -206.31m, "Bill: Car insurance", auto: true)],
            Plan(Check(jan1, 0)));

        var row = tl.Periods[0].Rows.Single(r => r.Description == "Bill: Car insurance");
        Assert.Equal(109.26m, row.Had);
        Assert.Equal(97.05m, row.Short);
        Assert.Equal(-97.05m, row.BalancesAfter[Bills]);
        Assert.Equal(500m, row.BalancesAfter[Checking]);
    }

    [Fact]
    public void The_minimum_kept_is_not_money_for_bills()
    {
        var tl = PlanTimeline.Build(Today, To, Accounts(checking: 0, bills: 300, keepBills: 100),
            [Entry(new(2026, 12, 22), Bills, -250m, "Bill: Phone")], Plan());

        var row = tl.Periods[0].Rows.Single(r => r.Description == "Bill: Phone");
        Assert.Equal(200m, row.Had);
        Assert.Equal(50m, row.Short);
    }

    [Fact]
    public void Periods_run_check_to_check_with_the_payday_moves_in_the_check()
    {
        var jan1 = new DateOnly(2027, 1, 1);
        var jan15 = new DateOnly(2027, 1, 15);
        var tl = PlanTimeline.Build(Today, To, Accounts(checking: 1000, bills: 0),
        [
            Entry(jan1, Checking, 2000m, "Income: Job", TransactionCategory.Income),
            Entry(jan1, Checking, -800m, "Set aside for big bills: Job to Bills", TransactionCategory.SetAsideTransfer),
            Entry(jan1, Bills, 800m, "Set aside for big bills: from Job", TransactionCategory.SetAsideTransfer),
            Entry(jan1, Bills, -750m, "Debt Payment: House"),
            Entry(new(2027, 1, 3), Checking, -100m, "Bill: Phone", auto: true)
        ], Plan(Check(jan1, 500), Check(jan15, 500)));

        Assert.Equal(3, tl.Periods.Count); // now, Jan 1, Jan 15
        var jan = tl.Periods[1];
        Assert.Equal(500m, tl.SpendingNow);   // a check's spending money for the two weeks until Jan 1
        Assert.Equal(3, jan.CheckRows.Count);
        Assert.Equal(1700m, jan.AfterCheck[Checking]); // 1000 − 500 spent + 2000 − 800 moved
        Assert.Equal(800m, jan.AfterCheck[Bills]);
        Assert.Equal(["Debt Payment: House", "Bill: Phone", "Spending money (gas, groceries and the rest)"], jan.Rows.Select(r => r.Description));
        Assert.Equal(1100m, jan.Closing[Checking]); // 1700 − 100 − 500 spending
        Assert.Equal(50m, jan.Closing[Bills]);
    }

    [Fact]
    public void Money_brought_over_is_not_spending_money()
    {
        var a = Check(new(2027, 1, 1), 1000, broughtOver: 6000);
        Assert.Equal(7000m, a.SafeToSpend);
        Assert.Equal(1000m, PlanTimeline.OwnSpending(a));
    }

    [Fact]
    public void Nothing_is_spent_before_a_check_that_comes_today()
    {
        var tl = PlanTimeline.Build(Today, To, Accounts(checking: 5000), [], Plan(Check(Today, 800), Check(Today.AddDays(14), 800)));

        Assert.Equal(0m, tl.SpendingNow);
        Assert.Empty(tl.Periods[0].Rows);
    }

    [Fact]
    public void The_overage_fills_short_envelopes_then_savings_minimum_then_savings()
    {
        var jan1 = new DateOnly(2027, 1, 1);
        var tl = PlanTimeline.Build(Today, To, Accounts(checking: 7000, bills: 100, savings: 62.02m, keepChecking: 1000, keepSavings: 1000),
        [
            Entry(new(2026, 12, 22), Bills, -300m, "Bill: Car insurance"),
            Entry(jan1, Savings, -647m, "Sinking Fund Payment: Maintenance Fee", TransactionCategory.SinkingFundPayment)
        ], Plan(Check(jan1, 0)));

        // Checking never needs more than its minimum: $6,000 over.
        Assert.Equal(6000m, tl.Overage);
        // Savings doesn't pay bills, so the Maintenance Fee taken from it isn't saved for: only its minimum is caught up.
        Assert.Collection(tl.Suggestions,
            m => { Assert.Equal(Bills, m.ToAccountId); Assert.Equal(200m, m.Amount); Assert.Contains("Car insurance", m.Reason); },
            m => { Assert.Equal(Savings, m.ToAccountId); Assert.Equal(938m, m.Amount); Assert.Contains("minimum", m.Reason); },
            m => { Assert.Equal(Savings, m.ToAccountId); Assert.Equal(4862m, m.Amount); });
    }

    [Fact]
    public void Savings_covers_checking_when_it_dips_under_its_minimum()
    {
        var tl = PlanTimeline.Build(Today, To, Accounts(checking: 1200, savings: 3000, keepChecking: 1000, keepSavings: 1000),
            [Entry(new(2026, 12, 22), Checking, -500m, "Bill: Rent")], Plan());

        Assert.Equal(0m, tl.Overage);
        var move = Assert.Single(tl.Suggestions);
        Assert.Equal(Savings, move.FromAccountId);
        Assert.Equal(Checking, move.ToAccountId);
        Assert.Equal(300m, move.Amount);   // checking drops to $700, $300 under its minimum
        Assert.Contains("Dec 22", move.Reason);
    }

    [Fact]
    public void With_a_spending_budget_each_check_fills_its_share_and_the_rest_is_overage()
    {
        var budget = new Obligation(ObligationKind.Spending, Checking, "Spending money (Checking)", 1000m, PlanAction.PayNow, null);
        var check = new PaycheckAllocation(new Paycheck(new(2027, 1, 1), "Job", 2000m, false, IncomeId: 1, BankAccountId: Checking), 0.5m,
            [new PlanLine(budget, 500m)]);

        Assert.Equal(500m, check.SpendingShare);
        Assert.Equal(1500m, check.SafeToSpend);           // the plan's leftover beyond bills and spending
        Assert.Equal(500m, PlanTimeline.OwnSpending(check)); // only the envelope is spent; the rest stays as overage
    }

    [Fact]
    public void A_fund_envelope_counts_contributions_scheduled_before_its_due_date()
    {
        var fund = new SinkingFund { Id = 2, Name = "Property tax", TargetAmount = 531.06m, CurrentSaved = 100m, NextDueDate = new(2027, 6, 5), BankAccountId = Bills, IsActive = true };
        var behind = new SinkingFund { Id = 1, Name = "Maintenance fee", TargetAmount = 647m, NextDueDate = new(2027, 1, 1), BankAccountId = Bills, IsActive = true };
        var contributions = Enumerable.Range(1, 5).Select(m =>
            Entry(new DateOnly(2027, m, 1), Bills, 88.51m, "Sinking Fund: Property tax", TransactionCategory.SinkingFundContribution))
            .Select(t => { t.ReferenceId = 2; return t; }).ToList();

        var envelopes = PlanTimeline.FundsAsEnvelopes([fund, behind], contributions);

        var maintenance = envelopes[0];
        Assert.Equal("Maintenance fee", maintenance.Name);
        Assert.Equal(647m, maintenance.Short);
        var tax = envelopes[1];
        Assert.Equal(100m, tax.HasNow);
        Assert.Equal(531.06m, tax.ByDueDate); // 100 + 5 × 88.51 = 542.55, capped at the target
        Assert.Equal(0m, tax.Short);
    }

    [Fact]
    public void Envelopes_fill_from_the_account_soonest_due_first()
    {
        var tl = PlanTimeline.Build(Today, To, Accounts(checking: 0, bills: 500, keepBills: 100),
        [
            Entry(new(2027, 1, 1), Bills, -300m, "Debt Payment: House"),
            Entry(new(2027, 1, 10), Bills, -250m, "Bill: Insurance"),
            Entry(new(2027, 1, 5), Bills, 400m, "Set aside for big bills: from Job", TransactionCategory.SetAsideTransfer)
        ], Plan());

        var house = tl.Envelopes.Single(e => e.Name == "Debt Payment: House");
        var insurance = tl.Envelopes.Single(e => e.Name == "Bill: Insurance");
        Assert.Equal(300m, house.HasNow);
        Assert.Equal(0m, house.Short);
        Assert.Equal(100m, insurance.HasNow);   // 400 above the minimum, house first
        Assert.Equal(250m, insurance.ByDueDate); // the Jan 5 move fills it
        Assert.Equal(0m, insurance.Short);
    }
}
