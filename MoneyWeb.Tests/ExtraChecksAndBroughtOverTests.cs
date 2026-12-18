using MoneyWeb.Data.Models;
using MoneyWeb.Data.Services;

namespace MoneyWeb.Tests;

public class ExtraChecksAndBroughtOverTests
{
    private static readonly DateOnly Today = new(2026, 12, 9);

    private static Income Hopsteiner => new()
    {
        Id = 1, Name = "Hopsteiner", EstimatedAmount = 2968.81m, Frequency = IncomeFrequency.SemiMonthly,
        NextPaymentDate = new(2026, 12, 15), BankAccountId = 1, IsActive = true, IncludeInPlan = true
    };

    // Bi-weekly from Dec 18: Jan 1, 15 and 29, so January has an extra check.
    private static Income Katie(bool extraShares = true) => new()
    {
        Id = 2, Name = "Katie", EstimatedAmount = 1113m, Frequency = IncomeFrequency.BiWeekly,
        NextPaymentDate = new(2026, 12, 18), BankAccountId = 1, IsActive = true, IncludeInPlan = true, ExtraChecksShareBills = extraShares
    };

    private static readonly Obligation Bills = new(ObligationKind.Bill, 1, "Bills", 1000, PlanAction.PayNow, null);

    [Theory]
    [InlineData(IncomeFrequency.BiWeekly, 2027, 1, 3)]   // Jan 1, 15, 29
    [InlineData(IncomeFrequency.BiWeekly, 2027, 2, 2)]   // Feb 12, 26
    [InlineData(IncomeFrequency.BiWeekly, 2026, 12, 2)]  // Dec 4, 18
    [InlineData(IncomeFrequency.Weekly, 2027, 1, 5)]     // every Friday: Jan 1, 8, 15, 22, 29
    [InlineData(IncomeFrequency.Weekly, 2027, 2, 4)]
    [InlineData(IncomeFrequency.SemiMonthly, 2027, 1, 2)]
    [InlineData(IncomeFrequency.Monthly, 2027, 1, 1)]
    public void Counts_a_months_checks_from_the_pay_schedule(IncomeFrequency frequency, int year, int month, int expected)
    {
        var income = new Income { Frequency = frequency, NextPaymentDate = new(2027, 1, 1) };
        Assert.Equal(expected, IncomeBasis.ChecksInMonth(income, year, month));
    }

    [Fact]
    public void A_yearly_check_counts_only_in_its_month()
    {
        var bonus = new Income { Frequency = IncomeFrequency.Yearly, NextPaymentDate = new(2027, 3, 10) };
        Assert.Equal(1, IncomeBasis.ChecksInMonth(bonus, 2028, 3));
        Assert.Equal(0, IncomeBasis.ChecksInMonth(bonus, 2027, 4));
    }

    [Fact]
    public void In_a_month_with_an_extra_check_every_check_shares_the_bills_and_they_add_up_to_the_month()
    {
        Income[] incomes = [Hopsteiner, Katie()];
        var paychecks = PaycheckPlanService.Paychecks(incomes, Today, new DateOnly(2027, 2, 28));
        var plan = PaycheckPlanService.Allocate(paychecks, [Bills], PaycheckPlanService.PlannedMonthlyIncome(incomes),
            PaycheckPlanService.IncomeBasisFor(incomes));

        var january = plan.Where(a => a.Paycheck.Date.Month == 1).ToList();
        Assert.Equal(5, january.Count);
        var extra = Assert.Single(january, a => a.Paycheck.IsExtra);
        Assert.False(extra.Paycheck.IsFree);
        Assert.NotEmpty(extra.Lines);
        Assert.InRange(january.Sum(a => a.Lines.Sum(l => l.Amount)), 999.95m, 1000.05m);

        // A Katie check carries less in January (three checks) than in February (two).
        var janKatie = january.First(a => a.Paycheck.IncomeId == 2).Lines.Sum(l => l.Amount);
        var febKatie = plan.First(a => a.Paycheck.Date.Month == 2 && a.Paycheck.IncomeId == 2).Lines.Sum(l => l.Amount);
        Assert.True(janKatie < febKatie);
        Assert.InRange(plan.Where(a => a.Paycheck.Date.Month == 2).Sum(a => a.Lines.Sum(l => l.Amount)), 999.95m, 1000.05m);
    }

    [Fact]
    public void An_extra_check_kept_free_carries_nothing_and_the_others_carry_the_usual_share()
    {
        Income[] incomes = [Hopsteiner, Katie(extraShares: false)];
        var paychecks = PaycheckPlanService.Paychecks(incomes, Today, new DateOnly(2027, 1, 31));
        var plan = PaycheckPlanService.Allocate(paychecks, [Bills], PaycheckPlanService.PlannedMonthlyIncome(incomes),
            PaycheckPlanService.IncomeBasisFor(incomes));

        var extra = Assert.Single(plan, a => a.Paycheck.IsExtra);
        Assert.True(extra.Paycheck.IsFree);
        Assert.Empty(extra.Lines);
        Assert.InRange(plan.Where(a => a.Paycheck.Date.Month == 1).Sum(a => a.Lines.Sum(l => l.Amount)), 999.95m, 1000.05m);
    }

    // The Dec 15 check: $2,828 moved to the set-aside account (share plus catch-up) and $1,270.42 of other bills.
    private static PaycheckAllocation Dec15 => new(new Paycheck(new(2026, 12, 15), "Hopsteiner", 2968.81m, false, 1, 1), 0.5m,
        [new PlanLine(new Obligation(ObligationKind.Bill, 1, "Wells bills", 2540.84m, PlanAction.PayNow, null), 1270.42m)],
        PlannedMoves: [(3, 2828m)]);

    private static PaycheckAllocation Dec18 => new(new Paycheck(new(2026, 12, 18), "Katie", 1113m, false, 2, 1), 0.2m,
        [new PlanLine(new Obligation(ObligationKind.Bill, 1, "Wells bills", 2540.84m, PlanAction.PayNow, null), 500m)]);

    [Fact]
    public void Money_brought_over_covers_a_check_that_comes_up_short_and_the_rest_goes_to_the_first_check()
    {
        Assert.Equal(-1129.61m, Dec15.SafeToSpend);

        var result = PaycheckPlanService.ApplyBroughtOver([Dec18, Dec15], 1736.98m);

        var first = result[0];
        Assert.Equal(new DateOnly(2026, 12, 15), first.Paycheck.Date);
        Assert.Equal(1736.98m, first.BroughtOver);
        Assert.Equal(607.37m, first.SafeToSpend);
        Assert.Equal(0m, result[1].BroughtOver);
    }

    [Fact]
    public void Money_brought_over_goes_to_short_checks_in_date_order_and_a_check_is_short_only_when_it_runs_out()
    {
        var shortLater = Dec18 with { Lines = [new PlanLine(Bills, 1313m)] };   // $200 short

        var plenty = PaycheckPlanService.ApplyBroughtOver([Dec15, shortLater], 1500m);
        Assert.Equal(1129.61m + (1500m - 1129.61m - 200m), plenty[0].BroughtOver);
        Assert.Equal(200m, plenty[1].BroughtOver);
        Assert.Equal(0m, plenty[1].SafeToSpend);

        var notEnough = PaycheckPlanService.ApplyBroughtOver([Dec15, shortLater], 1000m);
        Assert.Equal(1000m, notEnough[0].BroughtOver);
        Assert.Equal(-129.61m, notEnough[0].SafeToSpend);
        Assert.Equal(-200m, notEnough[1].SafeToSpend);
    }

    [Fact]
    public void Brought_over_is_the_lowest_balance_before_the_first_payday()
    {
        CashLine[] lines =
        [
            new(new(2026, 12, 12), "Wells", "Phone", -200m, TransactionCategory.Bill),
            new(new(2026, 12, 15), "Wells", "Power", -376.94m, TransactionCategory.Bill)   // on payday: the check's to carry
        ];
        var timeline = CashTimeline.Build(1736.98m, lines, Today, new DateOnly(2027, 1, 31));

        Assert.Equal(1536.98m, PaycheckPlanService.BroughtOverPool(timeline, 1736.98m, lines, Today, new DateOnly(2026, 12, 15)));
        Assert.Equal(0m, PaycheckPlanService.BroughtOverPool(timeline, 1736.98m, lines, Today, null));
    }

    [Fact]
    public void On_payday_brought_over_is_the_balance_less_what_is_still_pending_from_before_today()
    {
        CashLine[] lines =
        [
            new(new(2026, 12, 7), "Wells", "Overdue bill", -100m, TransactionCategory.Bill),
            new(Today, "Wells", "Income: Job", 2000m, TransactionCategory.Income),
            new(Today, "Wells", "Bill due today", -50m, TransactionCategory.Bill)
        ];
        var timeline = CashTimeline.Build(800m, lines, Today, new DateOnly(2027, 1, 31));

        Assert.Equal(700m, PaycheckPlanService.BroughtOverPool(timeline, 800m, lines, Today, Today));
    }

    [Fact]
    public void A_short_check_lists_the_payments_the_user_makes_before_the_next_check()
    {
        var shortCheck = Dec18 with { Lines = [new PlanLine(Bills, 1313m)] };   // $200 short, nothing brought over
        Paycheck[] paychecks = [Dec15.Paycheck, shortCheck.Paycheck, new(new(2027, 1, 1), "Hopsteiner", 2968.81m, false, 1, 1),
            new(new(2027, 1, 1), "Katie", 1113m, false, 2, 1)];
        CashLine[] lines =
        [
            new(new(2026, 12, 21), "Wells", "Debt Payment: BrightWay", -419m, TransactionCategory.DebtPayment, Movable: true),
            new(new(2026, 12, 25), "Wells", "Debt Payment: Nissan", -388.52m, TransactionCategory.DebtPayment),   // auto-draft
            new(new(2027, 1, 6), "Wells", "Bill: AT&T", -327.09m, TransactionCategory.Bill, Movable: true)        // after the next check
        ];

        var result = PaycheckPlanService.SuggestMoves([Dec15 with { BroughtOver = 1736.98m }, shortCheck], paychecks, lines, Today);

        Assert.Empty(result[0].Movable);   // not short
        Assert.Equal(["Debt Payment: BrightWay"], result[1].Movable.Select(l => l.Description));
    }

    [Fact]
    public void Only_payments_the_user_makes_and_has_not_sent_are_movable()
    {
        Assert.True(CashLine.IsMovable(new CashFlowTransaction { Amount = -50, Category = TransactionCategory.Bill }));
        Assert.False(CashLine.IsMovable(new CashFlowTransaction { Amount = -50, Category = TransactionCategory.Bill, IsAutoDraft = true }));
        Assert.False(CashLine.IsMovable(new CashFlowTransaction { Amount = -50, Category = TransactionCategory.Bill, IsSubmitted = true }));
        Assert.False(CashLine.IsMovable(new CashFlowTransaction { Amount = -50, Category = TransactionCategory.SetAsideTransfer }));
        Assert.False(CashLine.IsMovable(new CashFlowTransaction { Amount = 50, Category = TransactionCategory.Income }));
    }

    [Fact]
    public void A_days_entries_sort_income_set_aside_auto_draft_direct_payment_then_projected()
    {
        var day = new DateOnly(2026, 12, 15);
        CashFlowTransaction[] rows =
        [
            new() { Id = 1, TransactionDate = day, Description = "Projected", Amount = -10, Category = TransactionCategory.Bill },
            new() { Id = 2, TransactionDate = day, Description = "Set aside", Amount = -2828, Category = TransactionCategory.SetAsideTransfer },
            new() { Id = 3, TransactionDate = day, Description = "Direct", Amount = -20, Category = TransactionCategory.Bill, IsSubmitted = true },
            new() { Id = 4, TransactionDate = day, Description = "Auto-draft", Amount = -30, Category = TransactionCategory.Bill, IsAutoDraft = true },
            new() { Id = 5, TransactionDate = day, Description = "Income", Amount = 2968.81m, Category = TransactionCategory.Income },
            new() { Id = 6, TransactionDate = day.AddDays(-1), Description = "Day before", Amount = -5, Category = TransactionCategory.Bill }
        ];

        Assert.Equal(["Day before", "Income", "Set aside", "Auto-draft", "Direct", "Projected"],
            rows.InDayOrder().Select(t => t.Description));
    }

    [Fact]
    public void Money_in_sorts_largest_first_and_each_paycheck_is_followed_by_what_it_pays()
    {
        // Two paychecks and a bonus the same day; each paycheck's set-aside and per-paycheck debt go right under it.
        const int hopsteiner = 1, katie = 2, massanutten = 30;
        var day = new DateOnly(2026, 12, 18);
        CashFlowTransaction[] rows =
        [
            new() { Id = 1, TransactionDate = day, Description = "Income: Katie", Amount = 1200, Category = TransactionCategory.Income, ReferenceId = katie },
            new() { Id = 2, TransactionDate = day, Description = "Income: Hopsteiner Bonus", Amount = 6000, Category = TransactionCategory.Income, ReferenceId = hopsteiner, IsExtraPayment = true },
            new() { Id = 3, TransactionDate = day, Description = "Income: Hopsteiner", Amount = 2968.81m, Category = TransactionCategory.Income, ReferenceId = hopsteiner },
            new() { Id = 4, TransactionDate = day, Description = "Set aside: Katie", Amount = -961, Category = TransactionCategory.SetAsideTransfer, ReferenceId = katie },
            new() { Id = 5, TransactionDate = day, Description = "Set aside: Hopsteiner", Amount = -1468, Category = TransactionCategory.SetAsideTransfer, ReferenceId = hopsteiner },
            new() { Id = 6, TransactionDate = day, Description = "Bill: Experian", Amount = -24.99m, Category = TransactionCategory.Bill, IsAutoDraft = true },
            new() { Id = 7, TransactionDate = day, Description = "Debt: Massanutten (Katie check)", Amount = -275, Category = TransactionCategory.DebtPayment, ReferenceId = massanutten },
            new() { Id = 8, TransactionDate = day, Description = "Debt: Wells Fargo", Amount = -340, Category = TransactionCategory.DebtPayment, ReferenceId = 31, IsSubmitted = true }
        ];

        var ordered = rows.InDayGroups(new Dictionary<int, int> { [massanutten] = katie });

        Assert.Equal(["Income: Hopsteiner Bonus", "Income: Hopsteiner", "Set aside: Hopsteiner", "Income: Katie",
                      "Set aside: Katie", "Debt: Massanutten (Katie check)", "Bill: Experian", "Debt: Wells Fargo"],
            ordered.Select(e => e.Tx.Description));
        Assert.Equal(["Set aside: Hopsteiner", "Set aside: Katie", "Debt: Massanutten (Katie check)"],
            ordered.Where(e => e.UnderPaycheck).Select(e => e.Tx.Description));
    }
}
