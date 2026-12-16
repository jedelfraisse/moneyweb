using MoneyWeb.Data.Models;
using MoneyWeb.Data.Services;

namespace MoneyWeb.Tests;

/// <summary>A one-time income (a bonus that may not come): never counted on; while expected it has its own card with
/// no bills, so it can be planned ahead; once it has come in it's just part of the balance.</summary>
public class OneTimeIncomeTests
{
    private static readonly DateOnly Today = new(2026, 12, 8);

    private static Income Job => new()
    {
        Id = 1, Name = "Job", EstimatedAmount = 2000, Frequency = IncomeFrequency.SemiMonthly,
        NextPaymentDate = new DateOnly(2026, 12, 15), IsActive = true, IncludeInPlan = true, BankAccountId = 1
    };

    private static Income Bonus => new()
    {
        Id = 2, Name = "Bonus", EstimatedAmount = 5000, Frequency = IncomeFrequency.Once,
        NextPaymentDate = new DateOnly(2026, 12, 20), IsActive = true, IncludeInPlan = true, BankAccountId = 1
    };

    private static readonly Obligation Rent = new(ObligationKind.Bill, 1, "Rent", 1500, PlanAction.PayNow, new DateOnly(2027, 1, 1), null, null);

    [Fact]
    public void It_comes_once_and_never_again()
    {
        var paychecks = PaycheckPlanService.Paychecks([Bonus], Today, new DateOnly(2028, 6, 30));
        var only = Assert.Single(paychecks);
        Assert.Equal(new DateOnly(2026, 12, 20), only.Date);
        Assert.True(only.IsOneTime);

        Assert.Single(IncomeProjection.Schedule(Bonus, 1, Today, 24));
    }

    [Fact]
    public void While_expected_it_carries_no_bills_and_the_other_checks_dont_change()
    {
        Assert.Equal(4000m, PaycheckPlanService.PlannedMonthlyIncome([Job, Bonus]));

        var paychecks = PaycheckPlanService.Paychecks([Job, Bonus], Today, new DateOnly(2026, 12, 31));
        var plan = PaycheckPlanService.Allocate(paychecks, [Rent], PaycheckPlanService.PlannedMonthlyIncome([Job, Bonus]),
            PaycheckPlanService.IncomeBasisFor([Job, Bonus]));

        var bonus = Assert.Single(plan, a => a.Paycheck.IncomeId == 2);
        Assert.True(bonus.Paycheck.IsFree);
        Assert.Empty(bonus.Lines);
        Assert.Equal(750m, plan.Single(a => a.Paycheck.IncomeId == 1).Lines.Sum(l => l.Amount));   // half the rent, as without it
    }

    [Fact]
    public void Even_set_to_share_bills_it_never_does()
    {
        var bonus = Bonus;
        bonus.ExtraChecksShareBills = true;
        var paychecks = PaycheckPlanService.Paychecks([Job, bonus], Today, new DateOnly(2026, 12, 31));
        var plan = PaycheckPlanService.Allocate(paychecks, [Rent], 4000m, PaycheckPlanService.IncomeBasisFor([Job, bonus]));

        Assert.Empty(plan.Single(a => a.Paycheck.IncomeId == 2).Lines);
        Assert.Equal(750m, plan.Single(a => a.Paycheck.IncomeId == 1).Lines.Sum(l => l.Amount));
    }

    [Fact]
    public void Money_brought_over_goes_to_the_checks_counted_on()
    {
        var early = Bonus;
        early.NextPaymentDate = new DateOnly(2026, 12, 10);   // before the job's first check
        var paychecks = PaycheckPlanService.Paychecks([Job, early], Today, new DateOnly(2026, 12, 31));
        var plan = PaycheckPlanService.Allocate(paychecks, [Rent], 4000m, PaycheckPlanService.IncomeBasisFor([Job, early]));

        var withPool = PaycheckPlanService.ApplyBroughtOver(plan, 300m);
        Assert.Equal(0m, withPool.Single(a => a.Paycheck.IncomeId == 2).BroughtOver);
        Assert.Equal(300m, withPool.First(a => a.Paycheck.IncomeId == 1).BroughtOver);
    }

    [Fact]
    public void Once_it_came_in_the_plan_has_no_card_for_it()
    {
        var cameIn = Bonus;
        cameIn.ReceivedOn = new DateOnly(2026, 12, 20);
        cameIn.ReceivedAmount = 4800;
        Assert.False(cameIn.IsExpectedOnce);
        Assert.Empty(IncomeProjection.Schedule(cameIn, 1, Today, 24));
    }

    [Fact]
    public void It_doesnt_move_the_other_checks_pay_windows()
    {
        var paychecks = PaycheckPlanService.Paychecks([Job, Bonus], Today, new DateOnly(2027, 2, 28));
        var counted = paychecks.Where(p => !p.IsOneTime).ToList();
        // Dec 15's window runs to the day before the check after next (Jan 1, then Jan 15): Jan 14, bonus or not.
        Assert.Equal(new DateOnly(2027, 1, 14), PaycheckPlanService.WindowEnd(counted, new DateOnly(2026, 12, 15), Today));
    }
}
