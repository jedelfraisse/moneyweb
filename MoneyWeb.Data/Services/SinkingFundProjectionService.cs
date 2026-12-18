using MoneyWeb.Data.Models;
using MoneyWeb.Data.Repositories.Interfaces;

namespace MoneyWeb.Data.Services;

public interface ISinkingFundProjectionService
{
    /// <summary>Push/refresh projected CF transactions for a Sinking Fund — a no-op if it has neither
    /// account set (nothing to project into).</summary>
    Task PushAsync(SinkingFund fund, int userId, int horizonMonths);
}

/// <summary>
/// Generates projected cash-flow transactions for a Sinking Fund:
/// - Both BankAccountId (Savings Account) and FundingAccountId (Transfer From) set → a paired monthly
///   transfer, outflow from the funding account and inflow to the savings account.
/// - Only one of the two set → a single "reserve" reminder transaction against whichever account it is —
///   BankAccountId when there's a bucket but no distinct source, or FundingAccountId when there's a
///   source but no separate savings bucket yet (e.g. a debt fee just linked to "what pays for this,"
///   with no transfer destination configured). Either way it's the same reservation semantics; only the
///   account differs.
/// A fund kept in an account no check lands in (savings) gets no contributions: each check moves its share there on
/// payday (see <see cref="FundMoves"/>), the same as a fund saved in a set-aside account.
/// Plus the lump-sum payment on each due date within the horizon, from the paid-from account (else where the money is
/// kept), and when those differ, a move of the saved money to the paid-from account a few days before.
///
/// Extracted from SinkingFunds.razor so the Debts page (linking a fee to a newly created fund) can
/// trigger the same push instead of creating a fund that silently never shows up anywhere in cash flow.
/// </summary>
public class SinkingFundProjectionService(ICashFlowRepository cfRepo, IBillRepository billRepo, IBankAccountRepository accountRepo,
    IIncomeRepository incomeRepo) : ISinkingFundProjectionService
{
    public async Task PushAsync(SinkingFund fund, int userId, int horizonMonths)
    {
        if (!fund.BankAccountId.HasValue && !fund.FundingAccountId.HasValue) return;

        // Entries the user changed stay; nothing is generated again next to them.
        var kept = (await cfRepo.GetForSourceAsync(fund.Id, userId, TransactionCategory.SinkingFundPayment))
            .Where(t => t.IsProjected && (t.IsManualOverride || t.IsSubmitted)).ToList();
        bool KeptNear(int accountId, DateOnly date) =>
            kept.Any(t => t.BankAccountId == accountId && Math.Abs(t.TransactionDate.DayNumber - date.DayNumber) <= SinkingFund.MoveDaysBeforeDue);
        await cfRepo.DeleteProjectedForSourceAsync(fund.Id, userId, TransactionCategory.SinkingFundPayment);
        await cfRepo.DeleteProjectedForSourceAsync(fund.Id, userId, TransactionCategory.SinkingFundContribution);

        var transactions = new List<CashFlowTransaction>();
        var today = DateOnly.FromDateTime(DateTime.Today);
        var cutoff = today.AddMonths(horizonMonths);

        // Both accounts set → a real transfer. Otherwise, whichever single account is actually set is
        // where the reservation reminder and the lump-sum payment post.
        var isRealTransfer = fund.BankAccountId.HasValue && fund.FundingAccountId.HasValue;
        var soloAccountId = fund.BankAccountId ?? fund.FundingAccountId!.Value;

        // Monthly contribution transfers within horizon
        var contribDate = today.AddMonths(1);
        contribDate = new DateOnly(contribDate.Year, contribDate.Month, 1); // first of month
        // Saved in a set-aside account, or kept in an account no check lands in (savings): the paycheck plan's payday
        // moves put the money there, check by check, so no contributions here.
        var accounts = (await accountRepo.GetAllAsync(userId)).ToDictionary(a => a.Id);
        var planned = FundMoves.Planned(await incomeRepo.GetAllAsync(userId, activeOnly: true));
        var keptIn = fund.BankAccountId is { } keptId ? accounts.GetValueOrDefault(keptId) : null;
        var savedByPaydayMoves = (fund.SaveInSetAsideAccount && fund.BankAccountId.HasValue)
                                 || FundMoves.FilledByPaydayMoves(fund, keptIn, planned);
        while (!savedByPaydayMoves && contribDate <= cutoff && contribDate < fund.NextDueDate)
        {
            if (isRealTransfer)
            {
                // Outflow from funding (source) account
                transactions.Add(new CashFlowTransaction
                {
                    UserId = userId,
                    BankAccountId = fund.FundingAccountId!.Value,
                    TransactionDate = contribDate,
                    Description = $"Sinking Fund: {fund.Name} – transfer to savings",
                    Amount = -fund.EffectiveMonthlyContribution,
                    Category = TransactionCategory.SinkingFundContribution,
                    ReferenceId = fund.Id,
                    IsProjected = true
                });
                // Inflow to savings (destination) account
                transactions.Add(new CashFlowTransaction
                {
                    UserId = userId,
                    BankAccountId = fund.BankAccountId!.Value,
                    TransactionDate = contribDate,
                    Description = $"Sinking Fund: {fund.Name} – contribution received",
                    Amount = fund.EffectiveMonthlyContribution,
                    Category = TransactionCategory.SinkingFundContribution,
                    ReferenceId = fund.Id,
                    IsProjected = true
                });
            }
            else
            {
                // Single-account bucket: show as a reservation reminder (negative = reserved/locked)
                transactions.Add(new CashFlowTransaction
                {
                    UserId = userId,
                    BankAccountId = soloAccountId,
                    TransactionDate = contribDate,
                    Description = $"Sinking Fund: {fund.Name} – reserve",
                    Amount = -fund.EffectiveMonthlyContribution,
                    Category = TransactionCategory.SinkingFundContribution,
                    ReferenceId = fund.Id,
                    IsProjected = true
                });
            }
            contribDate = contribDate.AddMonths(1);
        }

        // Lump-sum payment dates within horizon, from the paid-from account (else where the money is kept). A period
        // whose real bill has arrived is skipped: that bill's own payment (Bills / cash flow) is the payment now, and
        // projecting both would count it twice.
        var payingId = fund.PayingAccountId!.Value;
        var bills = (await billRepo.GetOccurrencesForSinkingFundAsync(userId))
            .Where(o => o.SinkingFundId == fund.Id)
            .ToList();
        var first = true;
        var payDate = fund.NextDueDate;
        while (payDate <= cutoff)
        {
            var bill = bills.FirstOrDefault(o => Math.Abs(o.DueDate.DayNumber - payDate.DayNumber) <= 31);
            if (bill is not null)
            {
                // Still to pay: the saved money moves to the account the bill is paid from.
                if (bill.Status != BillOccurrenceStatus.Confirmed)
                {
                    var billRow = (await cfRepo.GetForOccurrenceAsync(bill.Id, userId)).FirstOrDefault(t => t.IsProjected && t.Amount < 0);
                    AddPayMove(billRow?.BankAccountId ?? payingId, billRow?.TransactionDate ?? bill.PlannedPayDate ?? bill.DueDate,
                        bill.ActualAmount ?? bill.EstimatedAmount, first);
                }
                first = false;
                payDate = payDate.AddMonths(fund.PeriodMonths);
                continue;
            }
            AddPayMove(payingId, payDate, fund.TargetAmount, first);
            if (!KeptNear(payingId, payDate))
                transactions.Add(new CashFlowTransaction
                {
                    UserId = userId,
                    BankAccountId = payingId,
                    TransactionDate = payDate,
                    Description = $"Sinking Fund Payment: {fund.Name}",
                    Amount = -fund.TargetAmount,
                    Category = TransactionCategory.SinkingFundPayment,
                    ReferenceId = fund.Id,
                    IsProjected = true
                });
            first = false;
            payDate = payDate.AddMonths(fund.PeriodMonths);
        }

        // Kept in one account, paid from another: the saved money moves over a few days before the payment. With no
        // check left before then to finish filling the envelope, only what's saved moves; the paying account covers
        // the rest itself.
        void AddPayMove(int payFromId, DateOnly payOn, decimal amount, bool isNext)
        {
            if (fund.BankAccountId is not { } keptId || keptId == payFromId || amount <= 0) return;
            var moveOn = payOn.AddDays(-SinkingFund.MoveDaysBeforeDue);
            if (isNext && savedByPaydayMoves && !FundMoves.CheckBefore(planned, moveOn))
                amount = Math.Min(amount, fund.CurrentSaved);
            if (amount <= 0 || KeptNear(keptId, moveOn)) return;
            var keptName = accounts.GetValueOrDefault(keptId)?.Name ?? "savings";
            var transferId = Guid.NewGuid();
            var payName = accounts.GetValueOrDefault(payFromId)?.Name ?? "checking";
            transactions.Add(new CashFlowTransaction
            {
                UserId = userId, BankAccountId = keptId, TransactionDate = moveOn, TransferId = transferId,
                Description = FundMoves.MoveOutDescription(fund.Name, payName), Amount = -amount,
                Category = TransactionCategory.SinkingFundPayment, ReferenceId = fund.Id, IsProjected = true
            });
            transactions.Add(new CashFlowTransaction
            {
                UserId = userId, BankAccountId = payFromId, TransactionDate = moveOn, TransferId = transferId,
                Description = FundMoves.MoveInDescription(fund.Name, keptName), Amount = amount,
                Category = TransactionCategory.SinkingFundPayment, ReferenceId = fund.Id, IsProjected = true
            });
        }

        if (transactions.Count > 0)
            await cfRepo.BulkInsertProjectedAsync(transactions);
    }
}
