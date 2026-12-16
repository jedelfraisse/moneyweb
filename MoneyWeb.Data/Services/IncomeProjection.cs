using MoneyWeb.Data.Models;

namespace MoneyWeb.Data.Services;

/// <summary>An income's projected cash-flow entries: one per payday from its next pay date through the horizon, into
/// the account it's deposited to. Used by the Income page and the demo builder.</summary>
public static class IncomeProjection
{
    public static List<CashFlowTransaction> Schedule(Income income, int userId, DateOnly today, int horizonMonths)
    {
        var result = new List<CashFlowTransaction>();
        if (income.BankAccountId is not int accountId) return result;
        if (income.IsOnce && (income.ReceivedOn is not null || !income.IsActive)) return result;   // came in, or won't
        var cutoff = today.AddMonths(horizonMonths);
        var probe = new Income { NextPaymentDate = income.NextPaymentDate, Frequency = income.Frequency };
        for (var guard = 0; probe.NextPaymentDate <= cutoff && guard < 600; guard++)
        {
            result.Add(new CashFlowTransaction
            {
                UserId = userId,
                BankAccountId = accountId,
                TransactionDate = probe.NextPaymentDate,
                Description = $"Income: {income.Name}",
                Amount = income.EstimatedAmount,   // positive = inflow
                Category = TransactionCategory.Income,
                ReferenceId = income.Id,
                IsProjected = true,
                IsManualOverride = false
            });
            probe.NextPaymentDate = probe.AdvancePaymentDate();
        }
        return result;
    }
}
