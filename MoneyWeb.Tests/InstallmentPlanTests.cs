using MoneyWeb.Data.Models;
using MoneyWeb.Data.Services;

namespace MoneyWeb.Tests;

/// <summary>Installment plans: a bill paid in installments that starts over each term, like an insurance premium.</summary>
public class InstallmentPlanTests
{
    /// <summary>The insurance example: $1,019.50 left this term at $203.31 a month plus a $3 installment fee, renewing
    /// every 6 months on June 10 for about the same premium in 6 payments, due on the 10th.</summary>
    private static Debt Insurance() => new()
    {
        Id = 1, Name = "Car & property insurance", DebtType = DebtType.InstallmentPlan,
        Balance = 1019.50m, MinimumPayment = 203.31m, PaymentDayOfMonth = 10,
        RenewalDate = new(2027, 6, 10), TermMonths = 6, RenewalPremium = 1215.00m,
        Fees = [new DebtFee { Name = "Installment fee", Amount = 3m, Frequency = DebtFeeFrequency.Monthly, IsActive = true }]
    };

    [Fact]
    public void Each_term_is_paid_in_monthly_installments_from_the_renewal_date()
    {
        var payments = Insurance().RenewalSchedule(new(2027, 1, 1), new(2027, 12, 31));

        Assert.Equal(
            [new(2027, 6, 10), new(2027, 7, 10), new(2027, 8, 10), new(2027, 9, 10), new(2027, 10, 10), new(2027, 11, 10),
             new(2027, 12, 10)], // the term after starts Dec 10
            payments.Select(p => p.Date));
        Assert.All(payments, p => Assert.Equal(202.50m, p.Amount));
        Assert.All(payments, p => Assert.Equal(3m, p.Fees));
        Assert.Equal(new DateOnly(2027, 12, 10), payments[^1].TermStart);
    }

    [Fact]
    public void The_last_installment_takes_the_cents()
    {
        var debt = Insurance();
        debt.RenewalPremium = 100m;
        debt.RenewalInstallments = 3;
        debt.Fees = [];

        var amounts = debt.RenewalSchedule(new(2027, 1, 1), new(2027, 11, 30)).Select(p => p.Amount);

        Assert.Equal([33.33m, 33.33m, 33.34m], amounts);
    }

    [Fact]
    public void A_due_day_before_the_renewal_day_starts_the_next_month()
    {
        var debt = Insurance();
        debt.PaymentDayOfMonth = 5;

        var first = debt.RenewalSchedule(new(2027, 1, 1), new(2027, 12, 31))[0];

        Assert.Equal(new DateOnly(2027, 7, 5), first.Date);
    }

    [Fact]
    public void Only_payments_from_today_on_are_returned()
    {
        // A renewal that has passed but wasn't started yet: its remaining installments are still coming.
        var payments = Insurance().RenewalSchedule(new(2027, 8, 1), new(2027, 9, 30));

        Assert.Equal([new(2027, 8, 10), new(2027, 9, 10)], payments.Select(p => p.Date));
    }

    [Fact]
    public void Nothing_is_projected_without_a_full_renewal_or_for_other_debts()
    {
        var noPremium = Insurance();
        noPremium.RenewalPremium = null;
        var noTerm = Insurance();
        noTerm.TermMonths = null;
        var loan = Insurance();
        loan.DebtType = DebtType.PersonalLoan;

        foreach (var debt in new[] { noPremium, noTerm, loan })
            Assert.Empty(debt.RenewalSchedule(new(2027, 1, 1), new(2028, 12, 31)));
    }

    [Fact]
    public void Payments_per_term_never_exceed_the_terms_months()
    {
        var debt = Insurance();
        debt.RenewalInstallments = 10;
        Assert.Equal(6, debt.InstallmentsPerTerm);

        debt.RenewalInstallments = null;
        Assert.Equal(6, debt.InstallmentsPerTerm);
    }

    [Fact]
    public void Starting_the_next_term_adds_its_premium_and_moves_the_renewal_on()
    {
        var debt = Insurance();
        debt.Balance = 3m; // the last installment fee still owed

        debt.StartNextTerm(1197m, 6);

        Assert.Equal(1200m, debt.Balance);
        Assert.Equal(200m, debt.MinimumPayment);
        Assert.Equal(1197m, debt.RenewalPremium);
        Assert.Equal(new DateOnly(2027, 12, 10), debt.RenewalDate);
    }

    [Fact]
    public void Starting_a_term_is_ignored_for_other_debts()
    {
        var debt = Insurance();
        debt.DebtType = DebtType.Other;

        debt.StartNextTerm(1200m, 6);

        Assert.Equal(1019.50m, debt.Balance);
        Assert.Equal(new DateOnly(2027, 6, 10), debt.RenewalDate);
    }

    [Fact]
    public void The_current_term_pays_off_with_the_fee_on_each_payment()
    {
        var schedule = new DebtPayoffService().Calculate([Insurance()], 203.31m).MinimumOnly.PaymentSchedule;

        // $1,019.50 at $203.31: five full payments and $2.95 left, each with the $3 fee, so $206.31 a month as billed.
        Assert.Equal([203.31m, 203.31m, 203.31m, 203.31m, 203.31m, 2.95m], schedule.Select(p => p.Amount));
        Assert.All(schedule, p => Assert.Equal(3m, p.FeesAmount));
    }
}
