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
}
