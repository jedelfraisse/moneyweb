using MoneyWeb.Data.Models;
using MoneyWeb.Data.Services;

namespace MoneyWeb.Tests;

/// <summary>Paying one bill or debt payment from a different account, this time only.</summary>
public class PayFromOtherAccountTests
{
    private const int Checking = 1, Savings = 2, Other = 3;

    private static CashFlowTransaction Payment(TransactionCategory category = TransactionCategory.DebtPayment) => new()
    {
        Id = 10, BankAccountId = Savings, TransactionDate = new(2026, 12, 20), Description = "Debt Payment: House",
        Amount = -2000, Category = category, ReferenceId = 1, IsProjected = true
    };

    [Fact]
    public void Moving_a_payment_remembers_its_usual_account_and_keeps_it_through_schedule_rebuilds()
    {
        var change = PaymentAccountService.Plan(Payment(), Checking);

        Assert.NotNull(change);
        Assert.Equal(Checking, change.BankAccountId);
        Assert.Equal(Savings, change.MovedFromAccountId);
        Assert.True(change.IsManualOverride);          // rebuilds keep it, and it stands for its period's payment
        Assert.False(change.WasManualBeforeMove);
        Assert.False(change.BackToUsual);
    }

    [Fact]
    public void Moving_it_back_puts_it_back_as_it_was()
    {
        var moved = Payment();
        moved.BankAccountId = Checking;
        moved.MovedFromAccountId = Savings;
        moved.IsManualOverride = true;

        var back = PaymentAccountService.Plan(moved, Savings);

        Assert.NotNull(back);
        Assert.True(back.BackToUsual);
        Assert.Null(back.MovedFromAccountId);
        Assert.False(back.IsManualOverride);           // an ordinary scheduled payment again
    }

    [Fact]
    public void A_payment_handled_by_hand_before_it_moved_stays_handled_when_it_comes_back()
    {
        // A payment scheduled by hand (or received, or an extra payment): a schedule rebuild must never drop it.
        var scheduled = Payment();
        scheduled.IsManualOverride = true;

        var moved = PaymentAccountService.Plan(scheduled, Checking)!;
        Assert.True(moved.WasManualBeforeMove);

        scheduled.BankAccountId = moved.BankAccountId;
        scheduled.MovedFromAccountId = moved.MovedFromAccountId;
        scheduled.WasManualBeforeMove = moved.WasManualBeforeMove;
        var back = PaymentAccountService.Plan(scheduled, Savings)!;

        Assert.True(back.IsManualOverride);
        Assert.True(PaymentAccountService.IsUserHandled(scheduled));
    }

    [Fact]
    public void Moving_again_to_a_third_account_still_remembers_the_usual_one()
    {
        var moved = Payment();
        moved.BankAccountId = Checking;
        moved.MovedFromAccountId = Savings;
        moved.IsManualOverride = true;

        var again = PaymentAccountService.Plan(moved, Other)!;

        Assert.Equal(Other, again.BankAccountId);
        Assert.Equal(Savings, again.MovedFromAccountId);
        Assert.False(again.BackToUsual);
    }

    [Fact]
    public void Only_pending_bill_debt_and_card_payments_not_yet_sent_can_move()
    {
        Assert.NotNull(PaymentAccountService.Plan(Payment(TransactionCategory.Bill), Checking));
        Assert.NotNull(PaymentAccountService.Plan(Payment(TransactionCategory.CardCharge), Checking));
        Assert.Null(PaymentAccountService.Plan(Payment(), Savings));    // already there

        var sent = Payment();
        sent.IsSubmitted = true;
        Assert.Null(PaymentAccountService.Plan(sent, Checking));

        var income = Payment(TransactionCategory.Income);
        income.Amount = 2000;
        Assert.Null(PaymentAccountService.Plan(income, Checking));
        Assert.Null(PaymentAccountService.Plan(Payment(TransactionCategory.SetAsideTransfer), Checking));
    }

    [Fact]
    public void A_payment_that_was_only_moved_still_shows_as_an_ordinary_scheduled_one()
    {
        var moved = Payment();
        moved.MovedFromAccountId = Savings;
        moved.IsManualOverride = true;

        Assert.False(PaymentAccountService.IsUserHandled(moved));
    }

    [Fact]
    public void Paying_one_from_checking_stops_the_set_aside_account_catching_up_for_it()
    {
        // The December house payment is due before the set-aside account can hold it. Paid from the set-aside
        // account, the Dec 15 check has to move extra to cover it; paid from checking instead, every check just moves
        // its normal share, which builds toward January's payment.
        var today = new DateOnly(2026, 12, 14);
        Obligation[] obligations = [new(ObligationKind.Debt, 1, "House", 2000, PlanAction.SetAside, null, Savings)];
        Income[] incomes =
        [
            new() { Id = 1, Name = "Job", EstimatedAmount = 2000, Frequency = IncomeFrequency.SemiMonthly,
                    NextPaymentDate = new(2026, 12, 15), BankAccountId = Checking }
        ];
        var planned = PaycheckPlanService.PlannedMonthlyIncome(incomes);
        var to = new DateOnly(2027, 1, 31);
        (DateOnly, decimal)[] december = [(new(2026, 12, 20), -2000m)], january = [(new(2027, 1, 20), -2000m)];

        var fromSetAside = PaycheckPlanService.PlanMoves(incomes, obligations, planned, today, to,
            new Dictionary<int, SetAsideCash> { [Savings] = new(500, [.. december, .. january]) });
        var fromChecking = PaycheckPlanService.PlanMoves(incomes, obligations, planned, today, to,
            new Dictionary<int, SetAsideCash> { [Savings] = new(500, january) });

        Assert.Equal(1500m, fromSetAside.First().Amount);                // $500 there + $1,500 covers December
        Assert.All(fromChecking, m => Assert.Equal(1000m, m.Amount));    // half of $2,000 a month, each check
        Assert.All(fromChecking, m => Assert.Equal(0m, m.CatchUp));
    }
}
