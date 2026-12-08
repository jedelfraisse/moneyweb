using MoneyWeb.Data.Models;

namespace MoneyWeb.Data.Services;

/// <summary>
/// Estimates the interest a checking or savings account earns from its APY, for showing in cash flow. Banks compound
/// daily and credit monthly; the estimate credits each month's interest on its last day, on the month's average daily
/// balance (days below zero earn nothing), and later months earn on it too. It's an estimate: rates change, and the
/// bank's crediting date may differ.
/// </summary>
public static class AccountInterest
{
    public const string Description = "Interest earned (estimate)";

    /// <summary>The monthly rate that compounds to the APY over a year: (1 + APY)^(1/12) − 1.</summary>
    public static decimal MonthlyRate(decimal apyPercent) =>
        apyPercent <= 0 ? 0 : (decimal)(Math.Pow(1 + (double)apyPercent / 100, 1.0 / 12) - 1);

    /// <summary>Roughly a month's interest on a balance, for "≈ $X a month" hints.</summary>
    public static decimal MonthlyOn(decimal balance, decimal? apyPercent) =>
        apyPercent is > 0 && balance > 0 ? Math.Round(balance * MonthlyRate(apyPercent.Value), 2) : 0;

    /// <summary>
    /// The estimated interest credited at the end of each month from today's month through <paramref name="to"/>,
    /// given the account's current balance and its pending cash flow (entries dated before today count as today,
    /// as everywhere else in cash flow). A month cut off by <paramref name="to"/> gets no credit.
    /// </summary>
    public static List<CashFlowTransaction> MonthlyCredits(BankAccount account, IEnumerable<CashFlowTransaction> pending,
        DateOnly today, DateOnly to)
    {
        var result = new List<CashFlowTransaction>();
        if (account.AnnualPercentageYield is not > 0 || account.AccountType is not (AccountType.Checking or AccountType.Savings))
            return result;

        var rate = MonthlyRate(account.AnnualPercentageYield.Value);
        var byDay = pending.Where(t => t.TransactionDate <= to)
            .GroupBy(t => t.TransactionDate < today ? today : t.TransactionDate)
            .ToDictionary(g => g.Key, g => g.Sum(t => t.Amount));

        var running = account.CurrentBalance;
        var balanceDays = 0m;
        var days = 0;
        for (var d = today; d <= to; d = d.AddDays(1))
        {
            running += byDay.GetValueOrDefault(d);
            balanceDays += Math.Max(0, running);
            days++;
            if (d.AddDays(1).Day != 1) continue;   // not the last day of the month

            var amount = Math.Round(balanceDays / days * rate, 2);
            if (amount > 0)
            {
                running += amount;
                result.Add(new CashFlowTransaction
                {
                    UserId = account.UserId, BankAccountId = account.Id, TransactionDate = d,
                    Description = $"{Description}, {account.AnnualPercentageYield.Value:0.##}% APY",
                    Amount = amount, Category = TransactionCategory.Other, IsProjected = true
                });
            }
            balanceDays = 0;
            days = 0;
        }
        return result;
    }
}
