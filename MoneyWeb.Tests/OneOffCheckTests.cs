using MoneyWeb.Data.Models;
using MoneyWeb.Data.Services;

namespace MoneyWeb.Tests;

/// <summary>A one-off check from an income source (a bonus, a reimbursement): never counted on; while it's pending it
/// has its own card with no bills, so it can be planned ahead; once cleared it's just part of the balance.</summary>
public class OneOffCheckTests
{
    private static readonly DateOnly Today = new(2026, 12, 8);

    private static Income Job => new()
    {
        Id = 1, Name = "Job", EstimatedAmount = 2000, Frequency = IncomeFrequency.SemiMonthly,
        NextPaymentDate = new DateOnly(2026, 12, 15), IsActive = true, IncludeInPlan = true, BankAccountId = 1
    };

    private static CashFlowTransaction Bonus(DateOnly on) => new()
    {
        Id = 9, UserId = 1, BankAccountId = 1, TransactionDate = on, Description = "Bonus from Job", Amount = 5000,
        Category = TransactionCategory.Income, ReferenceId = 1, IsProjected = true, IsManualOverride = true, IsExtraPayment = true
    };

    private static readonly Obligation Rent = new(ObligationKind.Bill, 1, "Rent", 1500, PlanAction.PayNow, new DateOnly(2027, 1, 1), null, null);

    private static List<Paycheck> With(CashFlowTransaction check) =>
        PaycheckPlanService.Paychecks([Job], Today, new DateOnly(2026, 12, 31)).Append(PaycheckPlanService.OneOffPaycheck(check))
            .OrderBy(p => p.Date).ToList();

    [Fact]
    public void Only_an_extra_income_entry_is_a_one_off_check()
    {
        Assert.True(Bonus(Today).IsOneOffCheck);
        var payday = Bonus(Today);
        payday.IsExtraPayment = false;
        Assert.False(payday.IsOneOffCheck);
        var extraDebtPayment = Bonus(Today);
        extraDebtPayment.Category = TransactionCategory.DebtPayment;
        Assert.False(extraDebtPayment.IsOneOffCheck);
    }

    [Fact]
    public void Pending_it_carries_no_bills_and_the_other_checks_dont_change()
    {
        var plan = PaycheckPlanService.Allocate(With(Bonus(new DateOnly(2026, 12, 20))), [Rent], 4000m, PaycheckPlanService.IncomeBasisFor([Job]));

        var bonus = Assert.Single(plan, a => a.Paycheck.IsOneTime);
        Assert.True(bonus.Paycheck.IsFree);
        Assert.Equal("Bonus from Job", bonus.Paycheck.IncomeName);
        Assert.Empty(bonus.Lines);
        Assert.Equal(750m, plan.First(a => !a.Paycheck.IsOneTime).Lines.Sum(l => l.Amount));   // half the rent, as without it
    }

    [Fact]
    public void An_amount_paid_per_check_from_its_income_isnt_taken_from_it()
    {
        var card = new Obligation(ObligationKind.Debt, 3, "Card", 400, PlanAction.PayNow, null, null, [1], PerPaycheck: 200);
        var plan = PaycheckPlanService.Allocate(With(Bonus(new DateOnly(2026, 12, 20))), [card], 4000m, PaycheckPlanService.IncomeBasisFor([Job]));

        Assert.Empty(plan.Single(a => a.Paycheck.IsOneTime).Lines);
        Assert.Equal(200m, plan.First(a => !a.Paycheck.IsOneTime).Lines.Sum(l => l.Amount));
    }

    [Fact]
    public void Money_brought_over_goes_to_the_checks_counted_on()
    {
        var plan = PaycheckPlanService.Allocate(With(Bonus(new DateOnly(2026, 12, 10))), [Rent], 4000m, PaycheckPlanService.IncomeBasisFor([Job]));

        var withPool = PaycheckPlanService.ApplyBroughtOver(plan, 300m);
        Assert.Equal(0m, withPool.Single(a => a.Paycheck.IsOneTime).BroughtOver);
        Assert.Equal(300m, withPool.First(a => !a.Paycheck.IsOneTime).BroughtOver);
    }
}
