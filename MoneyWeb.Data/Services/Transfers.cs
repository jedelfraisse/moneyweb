using MoneyWeb.Data.Models;
using MoneyWeb.Data.Repositories.Interfaces;

namespace MoneyWeb.Data.Services;

/// <summary>
/// Transfers between your own accounts: taken out of one on one day and put into the other, maybe a few days later
/// while it processes. Both sides are pending until they happen, and share a <see cref="CashFlowTransaction.TransferId"/>.
/// Payday set-aside transfers and a sinking fund's move to the account that pays it are transfers too; older ones
/// without the link are matched the way they always were (same income or fund, same day, opposite amount).
/// </summary>
public static class Transfers
{
    /// <summary>The kinds of entry that are one side of a transfer.</summary>
    public static bool IsTransfer(CashFlowTransaction t) =>
        t.TransferId is not null || t.Category is TransactionCategory.Transfer or TransactionCategory.SetAsideTransfer;

    /// <summary>The other side of a transfer, or null when <paramref name="t"/> isn't one (or its other side is gone).</summary>
    public static async Task<CashFlowTransaction?> OtherSideAsync(ICashFlowRepository repo, CashFlowTransaction t, int userId)
    {
        if (t.TransferId is { } id)
            return (await repo.GetTransferSidesAsync(id, userId)).FirstOrDefault(x => x.Id != t.Id && x.IsProjected);
        if (t.Category == TransactionCategory.SetAsideTransfer && t.ReferenceId is { } incomeId)
            return PaycheckPlanService.TransferPair(await repo.GetForSourceAsync(incomeId, userId, TransactionCategory.SetAsideTransfer), t);
        if (t.Category == TransactionCategory.SinkingFundPayment && t.ReferenceId is { } fundId)
            return FundMoves.Pair(await repo.GetForSourceAsync(fundId, userId, TransactionCategory.SinkingFundPayment), t);
        return null;
    }

    public static string OutDescription(string toAccount, string? note) =>
        string.IsNullOrWhiteSpace(note) ? $"Transfer to {toAccount}" : $"Transfer to {toAccount}: {note.Trim()}";

    public static string InDescription(string fromAccount, string? note) =>
        string.IsNullOrWhiteSpace(note) ? $"Transfer from {fromAccount}" : $"Transfer from {fromAccount}: {note.Trim()}";

    /// <summary>The two sides of a transfer as pending entries: out of <paramref name="from"/> on the take-out date, into
    /// <paramref name="to"/> on the day it's expected to land.</summary>
    public static (CashFlowTransaction Out, CashFlowTransaction In) Pair(int userId, BankAccount from, BankAccount to,
        DateOnly takeOut, DateOnly putIn, decimal amount, string? note, bool sent = false)
    {
        var id = Guid.NewGuid();
        return (
            new CashFlowTransaction
            {
                UserId = userId, BankAccountId = from.Id, TransactionDate = takeOut, Amount = -amount,
                Description = OutDescription(to.Name, note), Category = TransactionCategory.Transfer,
                IsProjected = true, IsSubmitted = sent, TransferId = id
            },
            new CashFlowTransaction
            {
                UserId = userId, BankAccountId = to.Id, TransactionDate = putIn, Amount = amount,
                Description = InDescription(from.Name, note), Category = TransactionCategory.Transfer,
                IsProjected = true, IsSubmitted = sent, TransferId = id
            });
    }
}

public record TransferResult(bool Ok, string? Error = null);

public interface ITransferService
{
    /// <summary>Adds a transfer: out of one account on <paramref name="takeOut"/>, into the other on
    /// <paramref name="putIn"/> (the same day or later, while it processes). Sent means it's already on its way.</summary>
    Task<TransferResult> AddAsync(int userId, int fromAccountId, int toAccountId, DateOnly takeOut, DateOnly putIn,
        decimal amount, string? note, bool sent = false);

    /// <summary>Changes a transfer's dates (and amount, when given) on both sides.</summary>
    Task<TransferResult> SetDatesAsync(CashFlowTransaction side, int userId, DateOnly takeOut, DateOnly putIn, decimal? amount = null);

    /// <summary>Marks both sides sent (on their way), with the day it was taken out and the day it should land.</summary>
    Task<TransferResult> MarkSentAsync(CashFlowTransaction side, int userId, DateOnly takeOut, DateOnly putIn);

    /// <summary>Back to pending, both sides.</summary>
    Task UnsendAsync(CashFlowTransaction side, int userId);

    /// <summary>The side taken out and the side put in.</summary>
    Task<(CashFlowTransaction? Out, CashFlowTransaction? In)> SidesAsync(CashFlowTransaction side, int userId);
}

public class TransferService(ICashFlowRepository cfRepo, IBankAccountRepository accountRepo) : ITransferService
{
    public async Task<TransferResult> AddAsync(int userId, int fromAccountId, int toAccountId, DateOnly takeOut, DateOnly putIn,
        decimal amount, string? note, bool sent = false)
    {
        if (fromAccountId == toAccountId) return new(false, "Pick two different accounts.");
        if (amount <= 0) return new(false, "The amount must be more than zero.");
        if (putIn < takeOut) return new(false, "It can't land before it's taken out.");
        var from = await accountRepo.GetByIdAsync(fromAccountId, userId);
        var to = await accountRepo.GetByIdAsync(toAccountId, userId);
        if (from is null || to is null) return new(false, "That account wasn't found.");
        var (outSide, inSide) = Transfers.Pair(userId, from, to, takeOut, putIn, amount, note, sent);
        await cfRepo.InsertManualAsync(outSide);
        await cfRepo.InsertManualAsync(inSide);
        return new(true);
    }

    public async Task<(CashFlowTransaction? Out, CashFlowTransaction? In)> SidesAsync(CashFlowTransaction side, int userId)
    {
        var other = await Transfers.OtherSideAsync(cfRepo, side, userId);
        return side.Amount < 0 ? (side, other) : (other, side);
    }

    public async Task<TransferResult> SetDatesAsync(CashFlowTransaction side, int userId, DateOnly takeOut, DateOnly putIn, decimal? amount = null)
    {
        if (putIn < takeOut) return new(false, "It can't land before it's taken out.");
        if (amount is <= 0) return new(false, "The amount must be more than zero.");
        var (outSide, inSide) = await SidesAsync(side, userId);
        if (outSide is not null) await cfRepo.UpdateManualOverrideDateAsync(outSide.Id, userId, takeOut, -amount);
        if (inSide is not null) await cfRepo.UpdateManualOverrideDateAsync(inSide.Id, userId, putIn, amount);
        return new(true);
    }

    public async Task<TransferResult> MarkSentAsync(CashFlowTransaction side, int userId, DateOnly takeOut, DateOnly putIn)
    {
        if (putIn < takeOut) return new(false, "It can't land before it's taken out.");
        var (outSide, inSide) = await SidesAsync(side, userId);
        if (outSide is not null) await cfRepo.MarkAsSubmittedAsync(outSide.Id, userId, takeOut);
        if (inSide is not null) await cfRepo.MarkAsSubmittedAsync(inSide.Id, userId, putIn);
        return new(true);
    }

    public async Task UnsendAsync(CashFlowTransaction side, int userId)
    {
        var (outSide, inSide) = await SidesAsync(side, userId);
        if (outSide is not null) await cfRepo.MarkAsUnsubmittedAsync(outSide.Id, userId);
        if (inSide is not null) await cfRepo.MarkAsUnsubmittedAsync(inSide.Id, userId);
    }
}
