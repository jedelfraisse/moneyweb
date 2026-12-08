using MoneyWeb.Data.Models;
using MoneyWeb.Data.Services;

namespace MoneyWeb.Tests;

public class PaycheckPlanTests
{
    private static readonly DateOnly Today = new(2026, 12, 1);

    [Theory]
    [InlineData(2026, 1, 2, false)]  // 1st bi-weekly payday of the month
    [InlineData(2026, 1, 16, false)] // 2nd
    [InlineData(2026, 1, 30, true)]  // 3rd → extra
    [InlineData(2026, 1, 29, true)]  // day 29+ is always a 3rd bi-weekly payday
    [InlineData(2026, 1, 28, false)]
    public void Third_biweekly_paycheck_in_a_month_is_extra(int y, int m, int d, bool extra)
    {
        Assert.Equal(extra, PaycheckPlanService.IsExtraPaycheck(IncomeFrequency.BiWeekly, new DateOnly(y, m, d)));
    }

    [Fact]
    public void Fifth_weekly_paycheck_is_extra_and_semimonthly_never_is()
    {
        Assert.True(PaycheckPlanService.IsExtraPaycheck(IncomeFrequency.Weekly, new DateOnly(2026, 1, 30)));
        Assert.False(PaycheckPlanService.IsExtraPaycheck(IncomeFrequency.Weekly, new DateOnly(2026, 1, 23)));
        Assert.False(PaycheckPlanService.IsExtraPaycheck(IncomeFrequency.SemiMonthly, new DateOnly(2026, 1, 31)));
    }

    [Fact]
    public void Planned_income_counts_two_biweekly_paychecks_a_month()
    {
        var incomes = new[]
        {
            new Income { EstimatedAmount = 1000, Frequency = IncomeFrequency.BiWeekly },
            new Income { EstimatedAmount = 500, Frequency = IncomeFrequency.Weekly },
            new Income { EstimatedAmount = 3000, Frequency = IncomeFrequency.Monthly }
        };

        Assert.Equal(2000 + 2000 + 3000, PaycheckPlanService.PlannedMonthlyIncome(incomes));
    }

    [Fact]
    public void Each_paycheck_carries_its_share_and_the_mortgage_is_split()
    {
        // Semi-monthly $2,000 twice a month = $4,000 planned.
        Obligation[] obligations =
        [
            new(ObligationKind.Debt, 1, "Mortgage", 1800, PlanAction.PayNow, new DateOnly(2027, 1, 1)),
            new(ObligationKind.Bill, 2, "Electric", 200, PlanAction.SetAside, new DateOnly(2026, 12, 10))
        ];
        var paychecks = new[] { new Paycheck(new DateOnly(2026, 12, 1), "Job", 2000, false) };

        var a = PaycheckPlanService.Allocate(paychecks, obligations, plannedMonthlyIncome: 4000).Single();

        Assert.Equal(0.5m, a.ShareOfMonth);
        Assert.Equal(900m, a.PayNowTotal);       // half the mortgage
        Assert.Equal(100m, a.SetAsideTotal);     // half the electric bill
        Assert.Equal(1000m, a.SafeToSpend);
    }

    [Fact]
    public void Shares_follow_paycheck_size_for_two_earners()
    {
        Obligation[] obligations = [new(ObligationKind.Bill, 1, "Rent", 1500, PlanAction.SetAside, null)];
        var paychecks = new[]
        {
            new Paycheck(Today, "Big", 3000, false),
            new Paycheck(Today, "Small", 1000, false)
        };

        var result = PaycheckPlanService.Allocate(paychecks, obligations, plannedMonthlyIncome: 4000);

        Assert.Equal(1125m, result[0].SetAsideTotal); // 75% of rent
        Assert.Equal(375m, result[1].SetAsideTotal);  // 25%
    }

    [Fact]
    public void Extra_paycheck_carries_nothing()
    {
        Obligation[] obligations = [new(ObligationKind.Bill, 1, "Rent", 1500, PlanAction.SetAside, null)];

        var a = PaycheckPlanService.Allocate([new Paycheck(Today, "Job", 1000, IsExtra: true)], obligations, 2000).Single();

        Assert.Empty(a.Lines);
        Assert.Equal(1000m, a.SafeToSpend);
    }

    [Fact]
    public void Shortfall_shows_when_obligations_exceed_income()
    {
        var plan = new PaycheckPlan
        {
            PlannedMonthlyIncome = 3000,
            Obligations = [new(ObligationKind.Bill, 1, "Rent", 3200, PlanAction.SetAside, null)]
        };

        Assert.Equal(200m, plan.MonthlyShortfall);
        Assert.Equal(-200m, plan.MonthlyLeftOver);
    }

    [Fact]
    public void Card_charged_bills_count_only_when_the_card_pays_them_off()
    {
        var payingCard = new Debt { Id = 10, Name = "Card A", DebtType = DebtType.CreditCard, PaymentDayOfMonth = 15, PayOffChargesMonthly = true };
        var carryingCard = new Debt { Id = 11, Name = "Card B", DebtType = DebtType.CreditCard, PaymentDayOfMonth = 15, PayOffChargesMonthly = false };
        Bill[] bills =
        [
            new() { Id = 1, Name = "Hulu", Amount = 13, Frequency = BillFrequency.Monthly, DayDue = 10, DebtId = 10 },
            new() { Id = 2, Name = "Gym", Amount = 30, Frequency = BillFrequency.Monthly, DayDue = 10, DebtId = 11 }
        ];
        var service = new PaycheckPlanService(null!, null!, null!, null!, null!, null!, null!, null!, null!, new DebtPayoffService());

        var obligations = service.BuildObligations(Today, bills, [payingCard, carryingCard], [], []);

        var hulu = Assert.Single(obligations);
        Assert.Equal(ObligationKind.CardPayoff, hulu.Kind);
        Assert.Equal(13m, hulu.Monthly);
    }

    [Fact]
    public void Debt_fees_saved_by_a_sinking_fund_are_not_counted_twice()
    {
        var mortgage = new Debt
        {
            Id = 1, Name = "House", Balance = 200000, MinimumPayment = 1500, IsActive = true,
            Fees =
            [
                new DebtFee { Name = "Insurance", Amount = 100, IsActive = true },
                new DebtFee { Name = "Property tax", Amount = 300, IsActive = true, SinkingFundId = 5 }
            ]
        };
        var fund = new SinkingFund { Id = 5, Name = "Property tax", MonthlyContribution = 300, IsActive = true };
        var service = new PaycheckPlanService(null!, null!, null!, null!, null!, null!, null!, null!, null!, new DebtPayoffService());

        var obligations = service.BuildObligations(Today, [], [mortgage], [], [fund]);

        Assert.Equal(1600m, obligations.Single(o => o.Kind == ObligationKind.Debt).Monthly);
        Assert.Equal(300m, obligations.Single(o => o.Kind == ObligationKind.SinkingFund).Monthly);
    }
}
