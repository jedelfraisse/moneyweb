namespace MoneyWeb.Data.Models;

public enum CashFlowAction
{
    Cleared = 0,
    Skipped = 1
}

/// <summary>A cleared or skipped cash-flow entry, kept for 30 days so the action can be undone.</summary>
public class CashFlowActionLog
{
    public int Id { get; set; }
    public int UserId { get; set; }
    public int BankAccountId { get; set; }
    public CashFlowAction Action { get; set; }
    public DateOnly TransactionDate { get; set; }
    public string Description { get; set; } = string.Empty;
    public decimal Amount { get; set; }
    public string Snapshot { get; set; } = "{}";
    public DateTime CreatedAt { get; set; }
    public DateTime? UndoneAt { get; set; }
}

/// <summary>
/// What a clear or skip changed, captured so it can be reversed. "Before" values are restored on undo only when the
/// record still holds the "after" value, so a later edit by the user is never overwritten.
/// </summary>
public class CashFlowUndoSnapshot
{
    public CashFlowTransaction Transaction { get; set; } = new();

    // Income: clearing or skipping a paycheck advances its next pay date.
    public DateOnly? IncomeNextPayBefore { get; set; }
    public DateOnly? IncomeNextPayAfter { get; set; }

    // Debt payment cleared: last payment date moves on (regular payment) and/or the balance drops (extra principal).
    public bool DebtPaymentCleared { get; set; }
    public DateOnly? DebtLastPaymentBefore { get; set; }
    public DateOnly? DebtLastPaymentAfter { get; set; }
    public decimal DebtBalanceReducedBy { get; set; }

    // Card payoff of a bill: the paid-through date moves on.
    public DateOnly? CardPaidThroughBefore { get; set; }
    public DateOnly? CardPaidThroughAfter { get; set; }
    public bool CardPaidThroughChanged { get; set; }

    // Bill occurrences touched: the exact linked one, or those matched by bill + pay date. Ones the action created are
    // whatever matches afterwards that isn't in this list.
    public bool OccurrencesTouched { get; set; }
    public int? OccurrenceBillId { get; set; }
    public DateOnly? OccurrencePayDate { get; set; }
    public int? LinkedOccurrenceId { get; set; }
    public List<BillOccurrence> OccurrencesBefore { get; set; } = [];

    /// <summary>The other side of a set-aside transfer (or of a sinking fund's move to the account that pays it),
    /// cleared or skipped along with it.</summary>
    public CashFlowTransaction? PairedTransaction { get; set; }

    /// <summary>The other side of a transfer, left pending because it was still processing, that clearing marked as on
    /// its way (undo takes that back).</summary>
    public int? PairMarkedSentId { get; set; }

    /// <summary>What clearing changed in sinking funds' saved amounts: a payday move into the account they're kept in
    /// adds to them, moving the money out to pay takes it off.</summary>
    public List<FundSavedChange> FundSaved { get; set; } = [];
}

public class FundSavedChange
{
    public int FundId { get; set; }
    public decimal Delta { get; set; }
}
