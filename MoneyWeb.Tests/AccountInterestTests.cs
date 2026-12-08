using MoneyWeb.Data.Models;
using MoneyWeb.Data.Services;

namespace MoneyWeb.Tests;

public class AccountInterestTests
{
    private static readonly DateOnly Today = new(2026, 12, 1);

    private static BankAccount Savings(decimal balance, decimal? apy, AccountType type = AccountType.Savings) =>
        new() { Id = 5, UserId = 1, Name = "Ally Savings", AccountType = type, CurrentBalance = balance, AnnualPercentageYield = apy };

    [Fact]
    public void Monthly_rate_compounds_to_the_apy()
    {
        var monthly = AccountInterest.MonthlyRate(3.2m);
        var yearly = Math.Pow(1 + (double)monthly, 12) - 1;
        Assert.Equal(0.032, yearly, 6);
    }

    [Fact]
    public void A_steady_balance_earns_a_month_of_interest_at_each_month_end_and_compounds()
    {
        var credits = AccountInterest.MonthlyCredits(Savings(10000, 3.2m), [], Today, new DateOnly(2027, 2, 28));

        Assert.Equal([new DateOnly(2026, 12, 31), new DateOnly(2027, 1, 31), new DateOnly(2027, 2, 28)],
            credits.Select(c => c.TransactionDate));
        Assert.Equal(26.28m, credits[0].Amount);   // 10,000 × ((1.032)^(1/12) − 1) = 10,000 × 0.0026284
        Assert.True(credits[1].Amount > credits[0].Amount);   // January also earns on December's interest
        Assert.All(credits, c => Assert.Equal(TransactionCategory.Other, c.Category));
    }

    [Fact]
    public void Interest_follows_the_average_daily_balance_and_ignores_days_below_zero()
    {
        // $3,100 lands on Dec 17, so the account holds it 15 of 31 days: an average of $1,500.
        CashFlowTransaction[] pending = [new() { TransactionDate = new DateOnly(2026, 12, 17), Amount = 3100 }];
        var december = AccountInterest.MonthlyCredits(Savings(0, 3.2m), pending, Today, new DateOnly(2026, 12, 31)).Single();
        Assert.Equal(Math.Round(1500 * AccountInterest.MonthlyRate(3.2m), 2), december.Amount);

        var overdrawn = AccountInterest.MonthlyCredits(Savings(-500, 3.2m), [], Today, new DateOnly(2026, 12, 31));
        Assert.Empty(overdrawn);
    }

    [Fact]
    public void No_estimate_without_an_apy_for_a_cut_off_month_or_for_other_account_types()
    {
        Assert.Empty(AccountInterest.MonthlyCredits(Savings(10000, null), [], Today, new DateOnly(2027, 3, 31)));
        Assert.Empty(AccountInterest.MonthlyCredits(Savings(10000, 3.2m), [], Today, new DateOnly(2026, 12, 30)));
        Assert.Empty(AccountInterest.MonthlyCredits(Savings(10000, 3.2m, AccountType.Credit), [], Today, new DateOnly(2027, 3, 31)));
    }
}
