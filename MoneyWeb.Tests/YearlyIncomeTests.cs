using MoneyWeb.Data.Models;
using MoneyWeb.Data.Services;

namespace MoneyWeb.Tests;

public class YearlyIncomeTests
{
    private static readonly DateOnly Today = new(2026, 12, 8);

    private static Income Job => new()
    {
        Id = 1, Name = "Job", EstimatedAmount = 2000, Frequency = IncomeFrequency.SemiMonthly,
        NextPaymentDate = new DateOnly(2026, 12, 15), IsActive = true, IncludeInPlan = true
    };

    private static Income Bonus => new()
    {
        Id = 2, Name = "Bonus", EstimatedAmount = 5000, Frequency = IncomeFrequency.Yearly,
        NextPaymentDate = new DateOnly(2026, 12, 20), IsActive = true, IncludeInPlan = true
    };

    /// <summary>The bonus with "This check shares its month's bills" off.</summary>
    private static Income FreeBonus
    {
        get { var b = Bonus; b.ExtraChecksShareBills = false; return b; }
    }

    [Fact]
    public void A_yearly_income_comes_once_a_year()
    {
        Assert.Equal(new DateOnly(2027, 12, 20), Bonus.AdvancePaymentDate());

        var bonuses = PaycheckPlanService.Paychecks([Bonus], Today, new DateOnly(2028, 6, 30));
        Assert.Equal([new DateOnly(2026, 12, 20), new DateOnly(2027, 12, 20)], bonuses.Select(p => p.Date));
    }

    [Fact]
    public void A_yearly_check_kept_free_carries_no_share_of_the_bills()
    {
        Assert.Equal(4000m, PaycheckPlanService.PlannedMonthlyIncome([Job, FreeBonus]));   // the bonus adds nothing monthly

        var rent = new Obligation(ObligationKind.Bill, 1, "Rent", 1500, PlanAction.PayNow, new DateOnly(2027, 1, 1), null, null);
        var paychecks = PaycheckPlanService.Paychecks([Job, FreeBonus], Today, new DateOnly(2026, 12, 31));
        var plan = PaycheckPlanService.Allocate(paychecks, [rent], PaycheckPlanService.PlannedMonthlyIncome([Job, FreeBonus]),
            PaycheckPlanService.IncomeBasisFor([Job, FreeBonus]));

        var bonus = Assert.Single(plan, a => a.Paycheck.IncomeId == 2);
        Assert.True(bonus.Paycheck.IsFree);
        Assert.Empty(bonus.Lines);
        Assert.Equal(750m, plan.Single(a => a.Paycheck.IncomeId == 1).Lines.Sum(l => l.Amount));   // half the rent
    }

    [Fact]
    public void A_yearly_check_shares_its_months_bills_by_default()
    {
        Assert.Equal(4000m, PaycheckPlanService.PlannedMonthlyIncome([Job, Bonus]));   // still not counted on monthly

        var rent = new Obligation(ObligationKind.Bill, 1, "Rent", 1500, PlanAction.PayNow, new DateOnly(2027, 1, 1), null, null);
        var paychecks = PaycheckPlanService.Paychecks([Job, Bonus], Today, new DateOnly(2026, 12, 31));
        var plan = PaycheckPlanService.Allocate(paychecks, [rent], PaycheckPlanService.PlannedMonthlyIncome([Job, Bonus]),
            PaycheckPlanService.IncomeBasisFor([Job, Bonus]));

        // December pays $9,000 in all (two $2,000 checks and the $5,000 bonus): the rent is spread over all of it.
        Assert.Equal(833.33m, plan.Single(a => a.Paycheck.IncomeId == 2).Lines.Sum(l => l.Amount));
        Assert.Equal(333.33m, plan.Single(a => a.Paycheck.IncomeId == 1).Lines.Sum(l => l.Amount));
    }

    [Fact]
    public void A_bill_paid_only_from_a_yearly_income_falls_back_to_every_check()
    {
        var gift = new Obligation(ObligationKind.Bill, 2, "Gifts", 100, PlanAction.PayNow, new DateOnly(2027, 1, 1), null, [2]);
        var paychecks = PaycheckPlanService.Paychecks([Job, FreeBonus], Today, new DateOnly(2026, 12, 31));
        var plan = PaycheckPlanService.Allocate(paychecks, [gift], PaycheckPlanService.PlannedMonthlyIncome([Job, FreeBonus]),
            PaycheckPlanService.IncomeBasisFor([Job, FreeBonus]));

        Assert.Equal(50m, plan.Single(a => a.Paycheck.IncomeId == 1).Lines.Sum(l => l.Amount));
    }
}
