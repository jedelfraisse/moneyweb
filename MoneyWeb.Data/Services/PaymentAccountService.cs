using MoneyWeb.Data.Models;
using MoneyWeb.Data.Repositories.Interfaces;

namespace MoneyWeb.Data.Services;

/// <summary>What moving a payment to another account changes on its cash-flow entry.</summary>
/// <param name="BackToUsual">It's going back to the account it usually comes from.</param>
public record PaymentAccountChange(int BankAccountId, int? MovedFromAccountId, bool WasManualBeforeMove, bool IsManualOverride,
    bool BackToUsual);

public interface IPaymentAccountService
{
    /// <summary>
    /// Pay one pending bill, debt or card payment from another checking or savings account, this time only — or back
    /// from its usual account. Later payments keep coming from the usual account, and the set-aside transfers are
    /// planned again, so a set-aside account stops catching up for a payment that no longer comes out of it.
    /// Returns false (and changes nothing) when the payment can't move or the account isn't the user's.
    /// </summary>
    Task<bool> MoveAsync(CashFlowTransaction payment, int toAccountId, int userId);
}

public class PaymentAccountService(
    ICashFlowRepository cfRepo,
    IBankAccountRepository accountRepo,
    IBillRepository billRepo,
    IBillCashFlowSyncService billSync,
    IDebtProjectionService debtProjection,
    IPaycheckPlanService planSvc) : IPaymentAccountService
{
    /// <summary>A pending payment the user hasn't sent yet, for a bill, a debt or a card payoff.</summary>
    public static bool CanMove(CashFlowTransaction t) =>
        t.IsProjected && t.Amount < 0 && !t.IsSubmitted
        && t.Category is TransactionCategory.Bill or TransactionCategory.DebtPayment or TransactionCategory.CardCharge;

    /// <summary>
    /// The change for moving <paramref name="t"/> to <paramref name="toAccountId"/>, or null if there's nothing to do.
    /// Moved away, it's marked as handled by the user so schedule rebuilds keep it, and the account it usually comes
    /// from is remembered. Moved back, it's as it was before it moved.
    /// </summary>
    public static PaymentAccountChange? Plan(CashFlowTransaction t, int toAccountId)
    {
        if (!CanMove(t) || toAccountId == t.BankAccountId) return null;
        var usual = t.MovedFromAccountId ?? t.BankAccountId;
        if (toAccountId == usual)
            return new PaymentAccountChange(toAccountId, null, false, t.WasManualBeforeMove, BackToUsual: true);
        return t.MovedFromAccountId is null
            ? new PaymentAccountChange(toAccountId, t.BankAccountId, t.IsManualOverride, true, BackToUsual: false)
            : new PaymentAccountChange(toAccountId, t.MovedFromAccountId, t.WasManualBeforeMove, true, BackToUsual: false);
    }

    /// <summary>Whether a payment was handled by the user apart from being moved (received, submitted, scheduled by
    /// hand, re-dated, an extra payment). A payment that was only moved still shows as an ordinary scheduled one.</summary>
    public static bool IsUserHandled(CashFlowTransaction t) =>
        t.IsManualOverride && (t.MovedFromAccountId is null || t.WasManualBeforeMove);

    public async Task<bool> MoveAsync(CashFlowTransaction payment, int toAccountId, int userId)
    {
        if (Plan(payment, toAccountId) is not { } change) return false;
        var target = (await accountRepo.GetAllAsync(userId)).FirstOrDefault(a => a.Id == toAccountId);
        if (target is null || target.AccountType is not (AccountType.Checking or AccountType.Savings)) return false;

        await cfRepo.SetPaymentAccountAsync(payment.Id, userId, change.BankAccountId, change.MovedFromAccountId,
            change.WasManualBeforeMove, change.IsManualOverride);

        // Back to an ordinary scheduled payment: let the schedule bring it in line, in case the bill or debt changed
        // while it was moved.
        if (change.BackToUsual && !change.IsManualOverride && payment.ReferenceId is { } sourceId)
        {
            if (payment.Category == TransactionCategory.DebtPayment)
                await debtProjection.PushDebtAsync(sourceId, userId);
            else if (await billRepo.GetByIdAsync(sourceId, userId) is { } bill)
                await billSync.SyncAsync(bill, userId);
        }

        await planSvc.PushSetAsideTransfersAsync(userId);
        return true;
    }
}
