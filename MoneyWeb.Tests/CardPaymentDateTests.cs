using MoneyWeb.Data.Models;

namespace MoneyWeb.Tests;

public class CardPaymentDateTests
{
    private static Debt CardDueOn(int? day) => new() { DebtType = DebtType.CreditCard, PaymentDayOfMonth = day };

    [Theory]
    [InlineData(2026, 11, 10, 2026, 12, 15)] // on the statement closing Nov 20 -> due Dec 15
    [InlineData(2026, 11, 20, 2026, 12, 15)] // closing day itself
    [InlineData(2026, 11, 22, 2027, 1, 15)]  // after closing -> next statement
    [InlineData(2026, 12, 25, 2027, 2, 15)]  // year rollover
    public void Charge_is_paid_on_the_first_due_date_after_its_statement(int y, int m, int d, int py, int pm, int pd)
    {
        Assert.Equal(new DateOnly(py, pm, pd), CardDueOn(15).CardPaymentDateFor(new DateOnly(y, m, d)));
    }

    [Fact]
    public void Due_day_past_month_end_uses_the_last_day()
    {
        // Jan 10 + 25 = Feb 4, and February has no 31st, so Feb 28.
        Assert.Equal(new DateOnly(2027, 2, 28), CardDueOn(31).CardPaymentDateFor(new DateOnly(2027, 1, 10)));
    }

    [Fact]
    public void Without_a_payment_day_assumes_about_a_month()
    {
        Assert.Equal(new DateOnly(2026, 12, 10), CardDueOn(null).CardPaymentDateFor(new DateOnly(2026, 11, 10)));
    }
}
