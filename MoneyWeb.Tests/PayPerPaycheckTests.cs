using MoneyWeb.Data.Models;
using MoneyWeb.Data.Services;

namespace MoneyWeb.Tests;

public class PayPerPaycheckTests
{
    private static readonly DateOnly Today = new(2026, 12, 8);

    private static Income Katie => new()
    {
        Id = 2, Name = "Katie", EstimatedAmount = 1100, Frequency = IncomeFrequency.BiWeekly,
        NextPaymentDate = new DateOnly(2026, 12, 18), BankAccountId = 1, IsActive = true, IncludeInPlan = true
    };

    private static Debt Massanutten(decimal balance = 21508.23m) => new()
    {
        Id = 17, Name = "Massanutten", Balance = balance, InterestRate = 0.179m, MinimumPayment = 379.57m, IsActive = true,
        PerPaycheckAmount = 250, PerPaycheckIncomeId = 2
    };

    [Fact]
    public void Pays_the_amount_on_every_paycheck_of_the_income()
    {
        var schedule = DebtProjectionService.PerPaycheckSchedule(Massanutten(), Katie, Today, new DateOnly(2027, 2, 28));

        Assert.Equal([new DateOnly(2026, 12, 18), new DateOnly(2027, 1, 1), new DateOnly(2027, 1, 15), new DateOnly(2027, 1, 29),
                      new DateOnly(2027, 2, 12), new DateOnly(2027, 2, 26)], schedule.Select(p => p.Date));
        Assert.All(schedule, p => Assert.Equal(250m, p.Amount));
    }

    [Fact]
    public void The_last_payment_is_just_what_is_left()
    {
        // $600 at 17.9%: $250, $250, then the rest plus a few dollars of interest.
        var schedule = DebtProjectionService.PerPaycheckSchedule(Massanutten(600), Katie, Today, new DateOnly(2027, 6, 30));

        Assert.Equal(3, schedule.Count);
        Assert.InRange(schedule[2].Amount, 100m, 110m);
        Assert.True(schedule.Sum(p => p.Amount) > 600m);   // interest included
    }

    [Fact]
    public void The_plan_shows_it_as_pay_now_on_each_of_that_incomes_paychecks_extra_ones_too()
    {
        var service = new PaycheckPlanService(null!, null!, null!, null!, null!, null!, null!, null!, null!, new DebtPayoffService());
        Income job = new() { Id = 1, Name = "Job", EstimatedAmount = 2936.36m, Frequency = IncomeFrequency.SemiMonthly, NextPaymentDate = new DateOnly(2026, 12, 15), BankAccountId = 1 };
        var obligations = service.BuildObligations(Today, [], [Massanutten()], [], [], null, null, [job, Katie]);

        var o = Assert.Single(obligations);
        Assert.Equal(PlanAction.PayNow, o.Action);
        Assert.Equal(500m, o.Monthly);   // 2 regular bi-weekly paychecks a month

        var paychecks = PaycheckPlanService.Paychecks([job, Katie], Today, new DateOnly(2027, 1, 31));
        var plan = PaycheckPlanService.Allocate(paychecks, obligations, PaycheckPlanService.PlannedMonthlyIncome([job, Katie]),
            PaycheckPlanService.PlannedMonthlyByIncome([job, Katie]));

        Assert.All(plan.Where(a => a.Paycheck.IncomeId == 2), a => Assert.Equal(250m, a.PayNowTotal));
        Assert.Contains(plan, a => a.Paycheck.IncomeId == 2 && a.Paycheck.IsExtra);   // Jan 29: the month's third
        Assert.All(plan.Where(a => a.Paycheck.IncomeId == 1), a => Assert.Empty(a.Lines));
    }

    [Fact]
    public void Paying_every_paycheck_finishes_sooner_with_less_interest_than_monthly()
    {
        var (perPaycheckDone, perPaycheckTotal, monthlyDone, monthlyTotal) = DebtProjectionService.ComparePayoff(Massanutten(), Katie, Today);

        Assert.NotNull(perPaycheckDone);
        Assert.NotNull(monthlyDone);
        Assert.True(perPaycheckDone < monthlyDone);
        Assert.True(perPaycheckTotal < monthlyTotal);
    }

    [Fact]
    public void A_past_due_amount_is_caught_up_once_the_extra_covers_it()
    {
        // $926.67 past due, $379.57 due on the 15th, $250 every other Friday from Dec 18. Dec 18 through Jun 4 is 13
        // paydays = $3,250, against $926.67 + 6 payments due (Dec–May) = $3,204.09. May 21 ($3,000) falls just short.
        var debt = Massanutten();
        debt.PastDueAmount = 926.67m;
        debt.PaymentDayOfMonth = 15;

        Assert.Equal(new DateOnly(2027, 6, 4), DebtProjectionService.CaughtUpBy(debt, Katie, Today));
    }

    [Fact]
    public void Not_caught_up_when_the_paychecks_dont_cover_the_regular_payment()
    {
        var debt = Massanutten();
        debt.PastDueAmount = 926.67m;
        debt.PaymentDayOfMonth = 15;
        debt.PerPaycheckAmount = 150;   // $3,900 a year against $4,554.84 due

        Assert.Null(DebtProjectionService.CaughtUpBy(debt, Katie, Today));
    }

    [Fact]
    public void No_catch_up_date_without_a_past_due_amount()
    {
        var debt = Massanutten();
        debt.PaymentDayOfMonth = 15;

        Assert.Null(DebtProjectionService.CaughtUpBy(debt, Katie, Today));
    }
}
