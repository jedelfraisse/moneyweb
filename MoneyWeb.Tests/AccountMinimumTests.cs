using MoneyWeb.Data.Models;
using MoneyWeb.Data.Services;

namespace MoneyWeb.Tests;

public class AccountMinimumTests
{
    private static readonly DateOnly Today = new(2026, 12, 1);

    private static BankAccount Checking(decimal balance, decimal? minimum, decimal? fee = null) =>
        new() { Id = 1, Name = "Checking", AccountType = AccountType.Checking, CurrentBalance = balance, MinimumBalance = minimum, BelowMinimumFee = fee };

    [Fact]
    public void Finds_the_first_drop_under_the_minimum_and_its_lowest_point()
    {
        CashFlowTransaction[] pending =
        [
            new() { TransactionDate = new DateOnly(2026, 12, 5), Amount = -700 },   // 1,000 → 300
            new() { TransactionDate = new DateOnly(2026, 12, 7), Amount = -100 },   // → 200
            new() { TransactionDate = new DateOnly(2026, 12, 15), Amount = 2000 },  // back above
            new() { TransactionDate = new DateOnly(2026, 12, 20), Amount = -2150 }  // a second dip, not reported
        ];

        var dip = AccountMinimum.FindDip(Checking(1000, 500, 12), pending, Today, new DateOnly(2026, 12, 31));

        Assert.NotNull(dip);
        Assert.Equal(new DateOnly(2026, 12, 5), dip.FirstDate);
        Assert.Equal(new DateOnly(2026, 12, 7), dip.LowDate);
        Assert.Equal(200m, dip.LowBalance);
        Assert.Equal(300m, dip.Under);
        Assert.Equal(12m, dip.Fee);
    }

    [Fact]
    public void No_dip_without_a_minimum_or_while_staying_above_it()
    {
        CashFlowTransaction[] pending = [new() { TransactionDate = new DateOnly(2026, 12, 5), Amount = -400 }];
        Assert.Null(AccountMinimum.FindDip(Checking(1000, null), pending, Today, new DateOnly(2026, 12, 31)));
        Assert.Null(AccountMinimum.FindDip(Checking(1000, 500), pending, Today, new DateOnly(2026, 12, 31)));
    }

    [Fact]
    public void Catch_up_keeps_a_set_aside_account_above_its_minimum()
    {
        // Ally holds $1,000 and keeps at least $500: only $500 counts toward the $1,000 bill on Dec 20.
        Obligation[] obligations = [new(ObligationKind.Bill, 1, "Insurance", 100, PlanAction.SetAside, null, 3)];
        Income[] incomes = [new() { Id = 1, Name = "Job", EstimatedAmount = 2000, Frequency = IncomeFrequency.SemiMonthly, NextPaymentDate = new(2026, 12, 15), BankAccountId = 1 }];
        var ally = new BankAccount { Id = 3, CurrentBalance = 1000, MinimumBalance = 500 };

        var moves = PaycheckPlanService.PlanMoves(incomes, obligations, 4000, Today, new DateOnly(2026, 12, 31),
            new Dictionary<int, SetAsideCash> { [3] = new(ally.CurrentBalance - ally.KeepAtLeast, [(new DateOnly(2026, 12, 20), -1000m)]) });

        Assert.Equal(500m, moves.Single().Amount);   // the $50 share plus $450 catch-up
    }
}
