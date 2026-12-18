using System.Text.Json;
using MoneyWeb.Data.Models;
using MoneyWeb.Data.Repositories.Interfaces;

namespace MoneyWeb.Data.Services;

public record UndoResult(bool Undone, string Message);

public interface ICashFlowActionService
{
    /// <summary>A pending entry happened: remove it from cash flow and update what it belongs to (income's next pay
    /// date, the debt's last payment and balance, the bill's occurrence, a card payoff). Returns the undo log id.</summary>
    Task<int> ClearAsync(CashFlowTransaction tx, int userId);

    /// <summary>A pending entry isn't going to happen: remove it (and the bill's open occurrence). Returns the undo log id.</summary>
    Task<int> SkipAsync(CashFlowTransaction tx, int userId);

    /// <summary>Put a cleared/skipped entry back, and reverse what the clear/skip changed — except values the user has
    /// edited since, which are left alone.</summary>
    Task<UndoResult> UndoAsync(int logId, int userId);

    /// <summary>Clears and skips from the last 30 days that can still be undone, newest first.</summary>
    Task<IReadOnlyList<CashFlowActionLog>> GetRecentAsync(int userId, int? bankAccountId = null);
}

public class CashFlowActionService(
    ICashFlowRepository cfRepo,
    ICashFlowActionLogRepository logRepo,
    IIncomeRepository incomeRepo,
    IBillRepository billRepo,
    IDebtRepository debtRepo,
    IDebtProjectionService debtProjection,
    ISinkingFundRepository fundRepo,
    IBankAccountRepository accountRepo) : ICashFlowActionService
{
    public Task<int> ClearAsync(CashFlowTransaction tx, int userId) => ApplyAsync(tx, userId, clearing: true);

    public Task<int> SkipAsync(CashFlowTransaction tx, int userId) => ApplyAsync(tx, userId, clearing: false);

    public async Task<IReadOnlyList<CashFlowActionLog>> GetRecentAsync(int userId, int? bankAccountId = null) =>
        (await logRepo.GetRecentAsync(userId, bankAccountId)).ToList();

    private async Task<int> ApplyAsync(CashFlowTransaction tx, int userId, bool clearing)
    {
        var snap = new CashFlowUndoSnapshot { Transaction = tx };

        // Income: whether cleared or skipped, this occurrence is resolved — advance NextPaymentDate to the period after
        // the occurrence actually being handled (tx.TransactionDate), not whatever NextPaymentDate holds.
        // A one-off check (a bonus, a reimbursement) comes on top of the income's paychecks: its next payday stays.
        if (tx.Category == TransactionCategory.Income && !tx.IsOneOffCheck && tx.ReferenceId is { } incomeId
            && await incomeRepo.GetByIdAsync(incomeId, userId) is { } income)
        {
            snap.IncomeNextPayBefore = income.NextPaymentDate;
            await incomeRepo.AdvanceNextPaymentFromAsync(incomeId, userId, tx.TransactionDate);
            snap.IncomeNextPayAfter = (await incomeRepo.GetByIdAsync(incomeId, userId))?.NextPaymentDate;
        }

        if (clearing && tx.Category == TransactionCategory.DebtPayment && tx.ReferenceId is { } debtId)
        {
            // Clearing a debt payment moves its last payment date (not for an extra payment), lowers the balance for
            // extra principal, deletes the entry and re-pushes projections.
            var before = await debtRepo.GetByIdAsync(debtId, userId);
            await debtProjection.ClearPaymentAsync(tx, userId);
            var after = await debtRepo.GetByIdAsync(debtId, userId);
            snap.DebtPaymentCleared = true;
            snap.DebtLastPaymentBefore = before?.LastPaymentDate;
            snap.DebtLastPaymentAfter = after?.LastPaymentDate;
            snap.DebtBalanceReducedBy = before is not null && after is not null ? Math.Max(0, before.Balance - after.Balance) : 0;
            return await LogAsync(tx, userId, clearing, snap);
        }

        if (tx.Category == TransactionCategory.CardCharge && tx.ReferenceId is { } cardBillId)
        {
            // Paying off (or skipping) a bill charged to a card: the charge already happened, so no occurrence is
            // recorded — the due date is remembered as done so it isn't generated again.
            snap.CardPaidThroughBefore = (await billRepo.GetByIdAsync(cardBillId, userId))?.CardPaidThrough;
            await billRepo.SetCardPaidThroughAsync(cardBillId, userId, tx.TransactionDate);
            snap.CardPaidThroughAfter = (await billRepo.GetByIdAsync(cardBillId, userId))?.CardPaidThrough;
            snap.CardPaidThroughChanged = true;
        }
        else if (tx.Category == TransactionCategory.Bill && tx.BillOccurrenceId is { } occId)
        {
            // Linked to one exact occurrence (one-offs, sinking-fund bills, anything added from the Bills page).
            snap.OccurrencesTouched = true;
            snap.LinkedOccurrenceId = occId;
            if (await billRepo.GetOccurrenceByIdAsync(occId, userId) is { } occ) snap.OccurrencesBefore = [occ];
            if (clearing) await billRepo.ConfirmOccurrenceAsync(occId, userId, Math.Abs(tx.Amount), tx.TransactionDate);
            else await billRepo.DeleteOccurrenceAsync(occId, userId);
        }
        else if (tx.Category == TransactionCategory.Bill && tx.ReferenceId is { } billId)
        {
            // Matched by bill + pay date: clearing closes (or records) that period's occurrence, skipping removes it.
            snap.OccurrencesTouched = true;
            snap.OccurrenceBillId = billId;
            snap.OccurrencePayDate = tx.TransactionDate;
            snap.OccurrencesBefore = await OccurrencesOnAsync(billId, userId, tx.TransactionDate);
            if (clearing) await billRepo.ConfirmPaymentByBillAndPayDateAsync(billId, userId, tx.TransactionDate, Math.Abs(tx.Amount));
            else await billRepo.DeleteOccurrenceByBillAndPayDateAsync(billId, userId, tx.TransactionDate);
        }

        else if (await Transfers.OtherSideAsync(cfRepo, tx, userId) is { } other)
        {
            // A transfer is two entries, out of one account and into another. Skipping it skips both. Clearing the side
            // taken out while the other is still processing (put in later than today) leaves that one pending, marked
            // on its way; otherwise both clear together.
            var stillComing = clearing && tx.Amount < 0 && other.TransactionDate > DateOnly.FromDateTime(DateTime.Today);
            if (stillComing)
            {
                if (!other.IsSubmitted)
                {
                    await cfRepo.MarkAsSubmittedAsync(other.Id, userId, other.TransactionDate);
                    snap.PairMarkedSentId = other.Id;
                }
            }
            else
            {
                snap.PairedTransaction = other;
                await cfRepo.DeleteAsync(other.Id, userId);
            }

            var cleared = stillComing ? new[] { tx } : new[] { tx, other };
            // Moved into an account sinking funds are kept in, on payday: the funds have that much more saved.
            if (clearing && tx.Category == TransactionCategory.SetAsideTransfer && cleared.FirstOrDefault(t => t.Amount > 0) is { } moveIn)
                await FillFundsAsync(moveIn, userId, snap);
            // A fund's saved money moved out to the account that pays its bill: the fund has that much less.
            if (clearing && tx.Category == TransactionCategory.SinkingFundPayment && tx.ReferenceId is { } fundId
                && cleared.FirstOrDefault(t => t.Amount < 0) is { } moveOut)
            {
                var fund = (await fundRepo.GetAllAsync(userId, activeOnly: false)).FirstOrDefault(f => f.Id == fundId);
                var taken = fund is null || fund.BankAccountId != moveOut.BankAccountId ? 0 : Math.Min(-moveOut.Amount, fund.CurrentSaved);
                if (taken > 0)
                {
                    await fundRepo.AdjustSavedAsync(fundId, userId, -taken);
                    snap.FundSaved.Add(new FundSavedChange { FundId = fundId, Delta = -taken });
                }
            }
        }

        await cfRepo.DeleteAsync(tx.Id, userId);
        return await LogAsync(tx, userId, clearing, snap);
    }

    public async Task<UndoResult> UndoAsync(int logId, int userId)
    {
        var log = await logRepo.GetByIdAsync(logId, userId);
        if (log is null || log.UndoneAt is not null) return new UndoResult(false, "That can't be undone any more.");
        if (!await logRepo.MarkUndoneAsync(logId, userId)) return new UndoResult(false, "That was already undone.");

        var snap = JsonSerializer.Deserialize<CashFlowUndoSnapshot>(log.Snapshot) ?? new CashFlowUndoSnapshot();
        var tx = snap.Transaction;

        // Bill occurrences first, so a re-created occurrence's new id can be linked from the restored entry.
        if (snap.OccurrencesTouched)
        {
            var current = snap.LinkedOccurrenceId is { } linkedId
                ? (await billRepo.GetOccurrenceByIdAsync(linkedId, userId) is { } o ? [o] : new List<BillOccurrence>())
                : snap.OccurrenceBillId is { } billId && snap.OccurrencePayDate is { } payDate
                    ? await OccurrencesOnAsync(billId, userId, payDate)
                    : [];
            var beforeIds = snap.OccurrencesBefore.Select(o => o.Id).ToHashSet();

            // Occurrences the clear created (e.g. recording an auto-draft as paid) go away again.
            foreach (var created in current.Where(o => !beforeIds.Contains(o.Id)))
                await billRepo.DeleteOccurrenceAsync(created.Id, userId);

            foreach (var before in snap.OccurrencesBefore)
            {
                if (current.Any(o => o.Id == before.Id))
                    await billRepo.UpdateOccurrenceAsync(before);
                else
                {
                    var newId = await billRepo.CreateOccurrenceAsync(before);
                    if (tx.BillOccurrenceId == before.Id) tx.BillOccurrenceId = newId;
                }
            }
        }

        if (snap.IncomeNextPayBefore is { } nextBefore && snap.IncomeNextPayAfter is { } nextAfter && tx.ReferenceId is { } incomeId)
            await incomeRepo.RestoreNextPaymentAsync(incomeId, userId, nextAfter, nextBefore);

        if (snap.CardPaidThroughChanged && tx.ReferenceId is { } cardBillId)
            await billRepo.RestoreCardPaidThroughAsync(cardBillId, userId, snap.CardPaidThroughAfter, snap.CardPaidThroughBefore);

        await cfRepo.RestoreAsync(tx);
        if (snap.PairedTransaction is { } pairedTx) await cfRepo.RestoreAsync(pairedTx);
        if (snap.PairMarkedSentId is { } sentId) await cfRepo.MarkAsUnsubmittedAsync(sentId, userId);
        foreach (var change in snap.FundSaved)
            await fundRepo.AdjustSavedAsync(change.FundId, userId, -change.Delta);

        if (snap.DebtPaymentCleared && tx.ReferenceId is { } debtId)
        {
            if (snap.DebtLastPaymentAfter != snap.DebtLastPaymentBefore)
                await debtRepo.RestoreLastPaymentAsync(debtId, userId, snap.DebtLastPaymentAfter, snap.DebtLastPaymentBefore);
            if (snap.DebtBalanceReducedBy > 0)
                await debtRepo.IncreaseBalanceAsync(debtId, userId, snap.DebtBalanceReducedBy);
            // Projections were re-pushed after the clear; push again from the restored last payment date. Generated
            // rows are regenerated, and the restored entry (if the user had acted on it) is kept.
            await debtProjection.PushDebtAsync(debtId, userId);
        }

        var verb = log.Action == CashFlowAction.Cleared ? "Clearing" : "Skipping";
        return new UndoResult(true, $"{verb} \"{log.Description}\" was undone. It's pending again on {log.TransactionDate:MMM d}.");
    }

    /// <summary>A payday move into an account sinking funds are kept in, filled check by check: split over its funds,
    /// soonest due first (see <see cref="FundMoves.Fill"/>).</summary>
    private async Task FillFundsAsync(CashFlowTransaction moveIn, int userId, CashFlowUndoSnapshot snap)
    {
        var account = await accountRepo.GetByIdAsync(moveIn.BankAccountId, userId);
        var planned = FundMoves.Planned(await incomeRepo.GetAllAsync(userId, activeOnly: true));
        var funds = (await fundRepo.GetAllAsync(userId, activeOnly: true))
            .Where(f => f.BankAccountId == moveIn.BankAccountId && FundMoves.FilledByPaydayMoves(f, account, planned)).ToList();
        var bills = funds.Count == 0 ? [] : await billRepo.GetOccurrencesForSinkingFundAsync(userId);
        foreach (var (fundId, amount) in FundMoves.Fill(funds, moveIn.Amount, moveIn.TransactionDate, bills))
        {
            await fundRepo.AdjustSavedAsync(fundId, userId, amount);
            snap.FundSaved.Add(new FundSavedChange { FundId = fundId, Delta = amount });
        }
    }

    private async Task<List<BillOccurrence>> OccurrencesOnAsync(int billId, int userId, DateOnly payDate) =>
        (await billRepo.GetOccurrencesAsync(billId, userId))
            .Where(o => o.PlannedPayDate == payDate || (o.PlannedPayDate is null && o.DueDate == payDate))
            .ToList();

    private Task<int> LogAsync(CashFlowTransaction tx, int userId, bool clearing, CashFlowUndoSnapshot snap) =>
        logRepo.CreateAsync(new CashFlowActionLog
        {
            UserId = userId,
            BankAccountId = tx.BankAccountId,
            Action = clearing ? CashFlowAction.Cleared : CashFlowAction.Skipped,
            TransactionDate = tx.TransactionDate,
            Description = tx.Description,
            Amount = tx.Amount,
            Snapshot = JsonSerializer.Serialize(snap)
        });
}
