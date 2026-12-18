namespace MoneyWeb.Data.Models;

public class CashFlowTransaction
{
    public int Id { get; set; }
    public int UserId { get; set; }
    public int BankAccountId { get; set; }
    public DateOnly TransactionDate { get; set; }
    public string Description { get; set; } = string.Empty;
    public decimal Amount { get; set; }             // positive = inflow, negative = outflow
    public TransactionCategory Category { get; set; }
    public int? ReferenceId { get; set; }           // FK to Debt, Bill, Income, or Loan depending on Category
    public int? DebtGroupId { get; set; }           // which debt group generated this row (for bulk regen)
    public int? BillOccurrenceId { get; set; }      // the specific bill occurrence this payment is for (incl. one-offs)
    public bool IsProjected { get; set; } = true;   // false = confirmed/cleared
    public bool IsSubmitted { get; set; }           // user notified vendor; awaiting clearance
    public bool IsManualOverride { get; set; }      // user customised this date — skip on auto-regen
    public bool IsAutoDraft { get; set; }           // vendor pulls automatically; date is fixed
    public bool IsExtraPayment { get; set; }        // debt payment on top of the monthly one, not in place of it; for income, a one-off check
    /// <summary>A one-off check from an income source (a bonus, a reimbursement): on top of its paychecks, not one of
    /// them. Stored as <see cref="IsExtraPayment"/> on an Income entry, kept by hand (<see cref="IsManualOverride"/>) so
    /// rebuilding the income's paydays leaves it. Not counted on until it's cleared.</summary>
    public bool IsOneOffCheck => Category == TransactionCategory.Income && IsExtraPayment;
    public ExtraPaymentKind? ExtraPaymentKind { get; set; } // what an extra payment goes toward (principal, escrow, other)
    public PayoffStrategy? GeneratedByStrategy { get; set; }
    /// <summary>Paid from this account this time only: the account the payment usually comes from. Null when it's in
    /// its usual account. A moved payment is marked <see cref="IsManualOverride"/> so schedule rebuilds keep it.</summary>
    public int? MovedFromAccountId { get; set; }
    /// <summary>Whether the payment was already <see cref="IsManualOverride"/> before it was moved (received, submitted,
    /// scheduled by hand, an extra payment); moving it back restores that.</summary>
    public bool WasManualBeforeMove { get; set; }

    /// <summary>Links the two sides of a transfer between accounts: taken out of one (negative) and put into the other
    /// (positive), maybe on a later day while it processes. Both sides share it, and are sent, cleared, skipped and
    /// undone together.</summary>
    public Guid? TransferId { get; set; }
    public DateTime CreatedAt { get; set; }
    public DateTime UpdatedAt { get; set; }
}

public enum TransactionCategory
{
    DebtPayment,
    Bill,
    LoanRepaymentReceived,
    Income,
    SinkingFundContribution,
    SinkingFundPayment,
    Other,
    /// <summary>Paying off a bill that was charged to a credit card / line of credit: leaves the account that pays the
    /// card on the card's due date. ReferenceId is the bill. Clearing it doesn't record a bill occurrence — the charge
    /// itself already happened on the card.</summary>
    CardCharge,
    /// <summary>A paycheck's share of the big bills, moved to the set-aside account on payday: an outflow from the
    /// account the paycheck lands in and a matching inflow to the set-aside account, on the same date. ReferenceId is
    /// the income. Clearing or skipping one side does the same to the other.</summary>
    SetAsideTransfer,
    /// <summary>Money moved between your own accounts by hand: taken out of one on one day and put into the other,
    /// maybe a few days later while it processes. The two sides share a <see cref="CashFlowTransaction.TransferId"/>.</summary>
    Transfer
}

/// <summary>
/// A single monthly debt payment from the simulation — used to populate projected cash flow.
/// </summary>
public record ScheduledPayment(
    int DebtId,
    string DebtName,
    DateOnly Date,
    decimal Amount,
    decimal FeesAmount,
    decimal BalanceAfter,
    decimal InterestAccrued);
