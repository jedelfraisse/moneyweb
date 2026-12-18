namespace MoneyWeb.Data.Models;

/// <summary>What kind of plan item a <see cref="PaidFromIncome"/> belongs to.</summary>
public enum PlanItemType
{
    Bill = 1,
    Debt = 2,
    SinkingFund = 3,
    /// <summary>A checking account's spending budget (the Spending envelope); ItemId is the account.</summary>
    SpendingBudget = 4
}

/// <summary>
/// One income chosen to pay a bill, debt or sinking fund in the paycheck plan. An item with none is paid by every
/// paycheck, shared by size; an item with some is paid only by those incomes' paychecks.
/// </summary>
public class PaidFromIncome
{
    public int Id { get; set; }
    public int UserId { get; set; }
    public PlanItemType ItemType { get; set; }
    public int ItemId { get; set; }
    public int IncomeId { get; set; }

    /// <summary>A fixed part of the item this income pays (50 = 50%), for splits such as a roommate's half. Null:
    /// shared with the item's other incomes by paycheck size. Not used by the plan yet.</summary>
    public decimal? Percent { get; set; }
}
