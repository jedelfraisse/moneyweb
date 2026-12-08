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
