using MoneyWeb.Data.Models;
using MoneyWeb.Data.Services;

namespace MoneyWeb.Tests;

public class PaycheckCashCheckTests
{
    private static readonly DateOnly Today = new(2026, 11, 30);

    private static CashLine Line(int month, int day, decimal amount, string what = "x") =>
        new(new DateOnly(2026, month, day), "Checking", what, amount, TransactionCategory.Bill);

    [Fact]
    public void Entries_from_before_today_are_applied_today()
    {
        var timeline = CashTimeline.Build(500, [Line(11, 15, -200), Line(12, 2, -100)], Today, new DateOnly(2026, 12, 10));

        Assert.Equal((Today, 300m), timeline.Lowest(Today, Today));
        Assert.Equal((new DateOnly(2026, 12, 2), 200m), timeline.Lowest(Today, new DateOnly(2026, 12, 10)));
    }

    [Fact]
    public void Window_runs_to_the_day_before_the_paycheck_after_next()
    {
        List<Paycheck> paychecks =
        [
            new(new DateOnly(2026, 12, 4), "Katie", 1153, false),
            new(new DateOnly(2026, 12, 15), "Job", 2936, false),
            new(new DateOnly(2026, 12, 18), "Katie", 1153, false)
        ];

        Assert.Equal(new DateOnly(2026, 12, 17), PaycheckPlanService.WindowEnd(paychecks, new DateOnly(2026, 12, 4), Today));
        // From today: next is Dec 4, after that Dec 15.
        Assert.Equal(new DateOnly(2026, 12, 14), PaycheckPlanService.WindowEnd(paychecks, Today, Today));
    }

    [Fact]
    public void Plan_amount_is_held_back_when_cash_flow_needs_it()
    {
        // Plan says $342 is free, but cash flow dips to -$188 before the paycheck after next.
        var allocation = new PaycheckAllocation(new Paycheck(new DateOnly(2026, 12, 4), "Katie", 1153, false), 0.141m,
            [new PlanLine(new Obligation(ObligationKind.Debt, 1, "House", 811, PlanAction.SetAside, null), 811)],
            CashLimit: 0, LowPointDate: new DateOnly(2026, 12, 16), LowPointBalance: -188);

        Assert.Equal(342m, allocation.SafeToSpend);
        Assert.Equal(0m, allocation.Spendable);
        Assert.Equal(342m, allocation.HeldBack);
    }

    [Fact]
    public void Plan_amount_stands_when_cash_flow_has_room()
    {
        var allocation = new PaycheckAllocation(new Paycheck(Today, "Job", 1000, false), 0.5m,
            [new PlanLine(new Obligation(ObligationKind.Bill, 1, "Rent", 600, PlanAction.SetAside, null), 600)],
            CashLimit: 2500);

        Assert.Equal(400m, allocation.Spendable);
        Assert.Equal(0m, allocation.HeldBack);
    }

    [Fact]
    public void Later_paychecks_assume_earlier_amounts_were_spent()
    {
        // $1,000 now; paychecks Dec 4 (+$500) and Dec 15 (+$500); a $1,200 bill on Dec 10.
        // Each plan says $400 is free. Dec 4 alone: lowest is $300 on Dec 10, so it can spend $300.
        // Dec 15 alone would see $300 still there plus its $500, but Dec 4's $300 was spent, so it sees $500.
        var timeline = CashTimeline.Build(1000,
            [Line(12, 4, 500), Line(12, 10, -1200), Line(12, 15, 500)], Today, new DateOnly(2027, 1, 31));
        List<Paycheck> paychecks =
        [
            new(new DateOnly(2026, 12, 4), "Job", 500, false),
            new(new DateOnly(2026, 12, 15), "Job", 500, false),
            new(new DateOnly(2027, 1, 4), "Job", 500, false),
            new(new DateOnly(2027, 1, 15), "Job", 500, false)
        ];
        PaycheckAllocation Plan(Paycheck p) => new(p, 0.1m,
            [new PlanLine(new Obligation(ObligationKind.Bill, 1, "Rent", 1000, PlanAction.SetAside, null), 100)]);

        var checkedPlan = PaycheckPlanService.ApplyCashLimits(paychecks.Take(2).Select(Plan), paychecks, timeline, Today);

        Assert.Equal(300m, checkedPlan[0].Spendable);
        Assert.Equal(0m, checkedPlan[0].EarlierSpending);
        Assert.Equal(300m, checkedPlan[1].EarlierSpending);
        Assert.Equal(400m, checkedPlan[1].Spendable);   // lowest after Dec 15 is $800 - $300 = $500, plan caps at $400
        // Spending both never goes below zero: $300 + $400 = $700 against a low of $300 by Dec 10 and $800 after Dec 15.
        Assert.True(timeline.Lowest(Today, new DateOnly(2026, 12, 14)).Balance - 300 >= 0);
        Assert.True(timeline.Lowest(new DateOnly(2026, 12, 15), new DateOnly(2027, 1, 14)).Balance - 700 >= 0);
    }
}
