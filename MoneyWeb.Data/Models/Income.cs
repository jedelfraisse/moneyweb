namespace MoneyWeb.Data.Models;

public enum IncomeType
{
    Salary = 0,
    Hourly = 1,
    Other = 2
}

public enum IncomeFrequency
{
    Weekly = 0,
    BiWeekly = 1,
    SemiMonthly = 2,    // 1st and 15th
    Monthly = 3,
    /// <summary>Once a year, e.g. a bonus. The plan treats it like an extra paycheck: the plan doesn't count on it
    /// monthly, but in its month it shares the bills with the other checks (or stays free, see
    /// <see cref="Income.ExtraChecksShareBills"/>).</summary>
    Yearly = 4,
    /// <summary>Once, on a known date, and maybe not at all, e.g. a bonus that isn't guaranteed. The plan doesn't count
    /// on it. When it comes in (cleared in cash flow, see <see cref="Income.ReceivedOn"/>), the plan suggests spreading
    /// it over the rest of that month's checks (<see cref="Income.ExtraChecksShareBills"/>). Skipped: it didn't come,
    /// and the income is set inactive. It's an Income, not a cash-flow entry, on purpose: if MoneyWeb ever tracks income
    /// tax, a bonus is part of the year's income like any paycheck.</summary>
    Once = 5
}

public class Income
{
    public int Id { get; set; }
    public int UserId { get; set; }
    public int? BankAccountId { get; set; }
    public string Name { get; set; } = string.Empty;
    public string? Description { get; set; }
    public IncomeType IncomeType { get; set; }
    public bool IsVariable { get; set; }
    public decimal EstimatedAmount { get; set; }
    public IncomeFrequency Frequency { get; set; }
    public DateOnly NextPaymentDate { get; set; }
    public bool IsActive { get; set; } = true;
    /// <summary>Counted on by the paycheck plan. Off for income the user doesn't want to plan around (a side gig,
    /// irregular bonuses) — it still shows in cash flow, just not in the plan or "safe to spend now".</summary>
    public bool IncludeInPlan { get; set; } = true;
    /// <summary>An extra check (a bi-weekly third, a weekly fifth, a yearly bonus) splits that month's bills with the
    /// month's other checks, like a regular one, so each check that month carries less. Off: it carries no bills and
    /// is all free for debt, savings or a buffer.</summary>
    public bool ExtraChecksShareBills { get; set; } = true;
    /// <summary>A one-time income (<see cref="IncomeFrequency.Once"/>): the day it came in, when it has.</summary>
    public DateOnly? ReceivedOn { get; set; }
    /// <summary>A one-time income: how much came in (the cleared amount).</summary>
    public decimal? ReceivedAmount { get; set; }
    public string? OwnerDisplayName { get; set; }
    public string? Notes { get; set; }
    public DateTime CreatedAt { get; set; }
    public DateTime UpdatedAt { get; set; }

    // Navigation (populated by join queries)
    public BankAccount? BankAccount { get; set; }

    public bool IsOnce => Frequency == IncomeFrequency.Once;

    /// <summary>A one-time income that hasn't come in yet.</summary>
    public bool IsExpectedOnce => IsOnce && ReceivedOn is null;

    /// <summary>Advances NextPaymentDate by one period based on Frequency. A one-time income has no next one:
    /// <see cref="DateOnly.MaxValue"/>, which ends any loop over paydays.</summary>
    public DateOnly AdvancePaymentDate()
    {
        return Frequency switch
        {
            IncomeFrequency.Weekly      => NextPaymentDate.AddDays(7),
            IncomeFrequency.BiWeekly    => NextPaymentDate.AddDays(14),
            IncomeFrequency.SemiMonthly => AdvanceSemiMonthly(),
            IncomeFrequency.Monthly     => NextPaymentDate.AddMonths(1),
            IncomeFrequency.Yearly      => NextPaymentDate.AddYears(1),
            IncomeFrequency.Once        => DateOnly.MaxValue,
            _                          => NextPaymentDate.AddMonths(1)
        };
    }

    private DateOnly AdvanceSemiMonthly()
    {
        // Toggles between the 1st and 15th of the month
        if (NextPaymentDate.Day < 15)
            return new DateOnly(NextPaymentDate.Year, NextPaymentDate.Month, 15);
        var next = NextPaymentDate.AddMonths(1);
        return new DateOnly(next.Year, next.Month, 1);
    }
}
