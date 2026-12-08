using MoneyWeb.Data.Models;
using MoneyWeb.Data.Services;

namespace MoneyWeb.Tests;

public class CardPayoffScheduleTests
{
    private static readonly DateOnly Today = new(2026, 11, 29);

    // Only the pure schedule is exercised, so the repositories aren't needed.
    private static readonly BillCashFlowSyncService Sync = new(null!, null!, new BillProjectionService(), null!, null!);

    private static readonly Debt Card = new() { DebtType = DebtType.CreditCard, PaymentDayOfMonth = 15 };

    private static Bill HuluOn10th(DateOnly chargesFrom, DateOnly? paidThrough = null) => new()
    {
        Name = "Hulu", Amount = 13m, Frequency = BillFrequency.Monthly, DayDue = 10,
        DebtId = 1, CardChargesFrom = chargesFrom, CardPaidThrough = paidThrough
    };

    [Fact]
    public void Each_charge_is_paid_on_the_card_due_date_after_its_statement()
    {
        var payoffs = Sync.CardPayoffs(HuluOn10th(new DateOnly(2026, 11, 1)), Card, Today);

        // Nov 10 charge -> Dec 15, Dec 10 -> Jan 15, ...
        Assert.Equal(13m, payoffs[new DateOnly(2026, 12, 15)]);
        Assert.Equal(13m, payoffs[new DateOnly(2027, 1, 15)]);
        Assert.All(payoffs.Keys, d => Assert.Equal(15, d.Day));
    }

    [Fact]
    public void Charges_from_before_the_bill_moved_to_the_card_are_not_paid_again()
    {
        // Moved to the card today: the Nov 10 charge was paid from the bank, so the first payoff is for Dec 10.
        var payoffs = Sync.CardPayoffs(HuluOn10th(Today), Card, Today);

        Assert.DoesNotContain(new DateOnly(2026, 12, 15), payoffs.Keys);
        Assert.Equal(new DateOnly(2027, 1, 15), payoffs.Keys.Min());
    }

    [Fact]
    public void A_cleared_due_date_is_not_generated_again()
    {
        var payoffs = Sync.CardPayoffs(HuluOn10th(new DateOnly(2026, 11, 1), paidThrough: new DateOnly(2026, 12, 15)), Card, Today);

        Assert.DoesNotContain(new DateOnly(2026, 12, 15), payoffs.Keys);
        Assert.Contains(new DateOnly(2027, 1, 15), payoffs.Keys);
    }

    [Fact]
    public void Weekly_charges_on_one_statement_add_up_on_its_due_date()
    {
        var bill = new Bill
        {
            Name = "Lunch plan", Amount = 10m, Frequency = BillFrequency.Weekly, DayDue = (int)DayOfWeek.Monday,
            DebtId = 1, CardChargesFrom = new DateOnly(2026, 11, 1)
        };

        var payoffs = Sync.CardPayoffs(bill, Card, Today);

        // Mondays Nov 2-16 are on the statement closing Nov 20 (due Dec 15).
        Assert.Equal(30m, payoffs[new DateOnly(2026, 12, 15)]);
    }
}
