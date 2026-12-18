namespace MoneyWeb.Data.Models;

public class BankAccount
{
    public int Id { get; set; }
    public int UserId { get; set; }
    public string Name { get; set; } = string.Empty;
    public AccountType AccountType { get; set; }
    public decimal CurrentBalance { get; set; }
    public string? Notes { get; set; }

    /// <summary>A separate account for big bills (e.g. a savings account at another bank). Each paycheck moves its
    /// share of the bills and debts paid from this account here, and this balance isn't counted as safe to spend.</summary>
    public bool IsSetAsideAccount { get; set; }

    /// <summary>For users without a set-aside account: big bills paid from this account are reserved here instead —
    /// each payday reserves the paycheck's share, paying the bill releases it, and only the rest is available.</summary>
    public bool ReserveBigBillsHere { get; set; }

    /// <summary>Annual percentage yield as a percent (3.20 = 3.20%), for checking and savings accounts. Cash flow shows
    /// the interest it's expected to earn at the end of each month. Null when it earns none.</summary>
    public decimal? AnnualPercentageYield { get; set; }

    /// <summary>"Keep at least": a floor (an emergency cushion, or the bank's minimum to avoid a fee). It doesn't count
    /// as available or safe to spend, and cash flow warns before the balance drops under it. Null: none.</summary>
    public decimal? MinimumBalance { get; set; }

    /// <summary>What the bank charges when the balance drops below <see cref="MinimumBalance"/>, if anything.</summary>
    public decimal? BelowMinimumFee { get; set; }

    /// <summary>Checking: the monthly spending money (gas, groceries and the rest), the plan's Spending envelope. Each
    /// check fills its share, and only what's left over beyond it is overage. Null: none set.</summary>
    public decimal? SpendingBudget { get; set; }

    /// <summary>The minimum to keep, or 0.</summary>
    public decimal KeepAtLeast => MinimumBalance is > 0 ? MinimumBalance.Value : 0;
    public string? OwnerDisplayName { get; set; }
    public DateTime CreatedAt { get; set; }
    public DateTime UpdatedAt { get; set; }
}

public enum AccountType
{
    Checking,
    Savings,
    Credit,
    Investment
}
