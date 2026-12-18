using MoneyWeb.Data.Models;
using MoneyWeb.Data.Services;

namespace MoneyWeb.Tests;

/// <summary>Transfers between your own accounts: two linked sides, each on its own day.</summary>
public class TransferTests
{
    private static readonly DateOnly Today = new(2026, 12, 18);

    [Fact]
    public void A_transfer_is_two_linked_sides_taken_out_and_put_in_on_their_own_days()
    {
        var from = new BankAccount { Id = 1, Name = "Wells Fargo" };
        var to = new BankAccount { Id = 3, Name = "Ally Savings" };

        var (outSide, inSide) = Transfers.Pair(1, from, to, Today, Today.AddDays(3), 250, "Emergency fund");

        Assert.Equal(-250m, outSide.Amount);
        Assert.Equal(250m, inSide.Amount);
        Assert.Equal(Today, outSide.TransactionDate);
        Assert.Equal(Today.AddDays(3), inSide.TransactionDate);
        Assert.Equal("Transfer to Ally Savings: Emergency fund", outSide.Description);
        Assert.Equal("Transfer from Wells Fargo: Emergency fund", inSide.Description);
        Assert.NotNull(outSide.TransferId);
        Assert.Equal(outSide.TransferId, inSide.TransferId);
        Assert.All(new[] { outSide, inSide }, t => Assert.Equal(TransactionCategory.Transfer, t.Category));
    }

    [Fact]
    public void Payday_set_aside_transfers_are_linked_pairs()
    {
        var income = new Income
        {
            Id = 1, Name = "Job", EstimatedAmount = 2000, Frequency = IncomeFrequency.BiWeekly, NextPaymentDate = Today,
            BankAccountId = 1, IsActive = true, IncludeInPlan = true
        };
        var bill = new Obligation(ObligationKind.Bill, 1, "Insurance", 600, PlanAction.SetAside, Today.AddMonths(1), MoveToAccountId: 2);

        var rows = PaycheckPlanService.SetAsideTransfers(1, [income], [bill], 4333.33m,
            new Dictionary<int, string> { [1] = "Checking", [2] = "Bills" }, Today, Today.AddMonths(2));

        Assert.NotEmpty(rows);
        foreach (var pair in rows.GroupBy(r => r.TransferId))
        {
            Assert.NotNull(pair.Key);
            Assert.Equal(2, pair.Count());
            Assert.Equal(0m, pair.Sum(r => r.Amount));
        }
    }

    [Fact]
    public void Only_transfer_entries_count_as_transfers()
    {
        Assert.True(Transfers.IsTransfer(new CashFlowTransaction { Category = TransactionCategory.Transfer }));
        Assert.True(Transfers.IsTransfer(new CashFlowTransaction { Category = TransactionCategory.SetAsideTransfer }));
        Assert.True(Transfers.IsTransfer(new CashFlowTransaction { Category = TransactionCategory.SinkingFundPayment, TransferId = Guid.NewGuid() }));
        Assert.False(Transfers.IsTransfer(new CashFlowTransaction { Category = TransactionCategory.Other }));
    }
}
