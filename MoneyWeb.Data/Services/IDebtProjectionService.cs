using MoneyWeb.Data.Models;

namespace MoneyWeb.Data.Services;

public interface IDebtProjectionService
{
    /// <summary>Push/refresh projected CF transactions for a debt (handles grouped and ungrouped).</summary>
    Task PushDebtAsync(int debtId, int userId);

    /// <summary>Push/refresh projected CF transactions for all debts in a group.</summary>
    Task PushGroupAsync(int groupId, int userId, bool includeManualOverrides = false);

    /// <summary>
    /// Put a payment the user is making on a debt into cash flow as pending. A regular payment stands in for that
    /// period's generated monthly payment (the nearest one within half a month), so it isn't counted twice. An extra
    /// payment (<see cref="CashFlowTransaction.IsExtraPayment"/>) is added on top and leaves it alone.
    /// </summary>
    Task SchedulePaymentAsync(CashFlowTransaction payment);

    /// <summary>
    /// A pending debt payment has cleared: remove it from cash flow and refresh the debt's projections. A regular
    /// payment also records the debt's last payment date, moving its next due date on; an extra payment doesn't. A
    /// principal-only extra payment lowers the debt's balance by its amount; escrow and other extras don't.
    /// </summary>
    Task ClearPaymentAsync(CashFlowTransaction payment, int userId);
}
