using MoneyWeb.Data.Models;
using MoneyWeb.Data.Services;

namespace MoneyWeb.Tests;

/// <summary>A due date picked in the past on the debt form: a payment still owed, added to cash flow as overdue.</summary>
public class OwedPastPaymentTests
{
    private static readonly DateOnly Today = new(2026, 12, 14);
    private static readonly DateOnly Dec1 = new(2026, 12, 1);

    private static Debt House() => new() { Id = 1, Name = "House", Balance = 200000, MinimumPayment = 2000, PaymentDayOfMonth = 1 };

    [Fact]
    public void A_past_due_date_not_yet_paid_is_owed()
    {
        Assert.True(DebtProjectionService.IsOwedPastPayment(House(), Dec1, Today));

        var lastPaidInNovember = House();
        lastPaidInNovember.LastPaymentDate = new(2026, 11, 1);
        Assert.True(DebtProjectionService.IsOwedPastPayment(lastPaidInNovember, Dec1, Today));
    }

    [Fact]
    public void Today_or_later_is_not_a_missed_payment()
    {
        Assert.False(DebtProjectionService.IsOwedPastPayment(House(), Today, Today));
        Assert.False(DebtProjectionService.IsOwedPastPayment(House(), new(2027, 1, 1), Today));
        Assert.False(DebtProjectionService.IsOwedPastPayment(House(), default, Today));
    }

    [Fact]
    public void A_payment_already_made_for_that_date_is_not_owed()
    {
        var paid = House();
        paid.LastPaymentDate = Dec1;
        Assert.False(DebtProjectionService.IsOwedPastPayment(paid, Dec1, Today));
    }

    [Fact]
    public void A_debt_paid_per_paycheck_follows_the_paydays_instead()
    {
        var perCheck = House();
        perCheck.PerPaycheckAmount = 500;
        perCheck.PerPaycheckIncomeId = 1;
        Assert.False(DebtProjectionService.IsOwedPastPayment(perCheck, Dec1, Today));
    }
}
