using MoneyWeb.Data.Models;
using MoneyWeb.Data.Services;

namespace MoneyWeb.Tests;

/// <summary>A set-aside transfer moved to another day in its pay period: both sides together, still that payday's.</summary>
public class SetAsideTransferDayTests
{
    private const int Checking = 1, Ally = 3;

    private static Income Job() => new()
    {
        Id = 1, Name = "Job", EstimatedAmount = 2000, Frequency = IncomeFrequency.SemiMonthly,
        NextPaymentDate = new(2026, 12, 15), BankAccountId = Checking
    };

    [Fact]
    public void A_transfer_can_move_within_its_pay_period()
    {
        // Semi-monthly: the 1st and the 15th. The Dec 15 check's period runs to Dec 31.
        var (from, through) = PaycheckPlanService.TransferDays(Job(), new DateOnly(2026, 12, 15));
        Assert.Equal(new DateOnly(2026, 12, 15), from);
        Assert.Equal(new DateOnly(2026, 12, 31), through);

        // Already moved to the 20th: still the Dec 15 check's period.
        Assert.Equal((new DateOnly(2026, 12, 15), new DateOnly(2026, 12, 31)),
            PaycheckPlanService.TransferDays(Job(), new DateOnly(2026, 12, 20)));
    }

    [Fact]
    public void A_transfer_for_a_check_already_cleared_can_move_up_to_the_next_check()
    {
        var job = Job();
        var (from, through) = PaycheckPlanService.TransferDays(job, new DateOnly(2026, 11, 30));
        Assert.Equal(DateOnly.MinValue, from);
        Assert.Equal(new DateOnly(2026, 12, 14), through);
    }

    [Fact]
    public void The_two_sides_pair_by_date_and_opposite_amount()
    {
        var day = new DateOnly(2026, 12, 15);
        CashFlowTransaction outSide = new() { Id = 1, BankAccountId = Checking, TransactionDate = day, Amount = -350, Category = TransactionCategory.SetAsideTransfer, ReferenceId = 1 };
        CashFlowTransaction inSide = new() { Id = 2, BankAccountId = Ally, TransactionDate = day, Amount = 350, Category = TransactionCategory.SetAsideTransfer, ReferenceId = 1 };
        CashFlowTransaction nextCheck = new() { Id = 3, BankAccountId = Ally, TransactionDate = day.AddDays(16), Amount = 350, Category = TransactionCategory.SetAsideTransfer, ReferenceId = 1 };

        Assert.Same(inSide, PaycheckPlanService.TransferPair([outSide, inSide, nextCheck], outSide));
        Assert.Same(outSide, PaycheckPlanService.TransferPair([outSide, inSide, nextCheck], inSide));
    }

    [Fact]
    public void A_transfer_moved_later_in_its_pay_period_still_counts_for_its_payday()
    {
        var names = new Dictionary<int, string> { [Checking] = "Wells Fargo", [Ally] = "Ally" };
        var outDescription = PaycheckPlanService.MoveOutDescription("Job", "Ally");
        var handled = PaycheckPlanService.HandledMoves([Job()], names, [(Checking, outDescription, new DateOnly(2026, 12, 18))]);

        Assert.True(handled(1, new DateOnly(2026, 12, 15), Ally));     // the Dec 15 check's move, sent on the 18th
        Assert.False(handled(1, new DateOnly(2027, 1, 1), Ally));      // the next check's isn't
    }

    [Fact]
    public void Moved_transfers_are_not_planned_again()
    {
        var job = Job();
        Obligation[] obligations = [new(ObligationKind.Debt, 1, "House", 2000, PlanAction.SetAside, null, Ally)];
        var names = new Dictionary<int, string> { [Checking] = "Wells Fargo", [Ally] = "Ally" };
        var handled = PaycheckPlanService.HandledMoves([job], names,
            [(Ally, PaycheckPlanService.MoveInDescription("Job"), new DateOnly(2026, 12, 18))]);

        var rows = PaycheckPlanService.SetAsideTransfers(9, [job], obligations, PaycheckPlanService.PlannedMonthlyIncome([job]),
            names, new DateOnly(2026, 12, 14), new DateOnly(2027, 1, 10), handled: handled);

        Assert.DoesNotContain(rows, r => r.TransactionDate == new DateOnly(2026, 12, 15));
        Assert.Contains(rows, r => r.TransactionDate == new DateOnly(2027, 1, 1));
    }
}
