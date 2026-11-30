using MoneyWeb.Data.Models;
using MoneyWeb.Data.Repositories.Interfaces;

namespace MoneyWeb.Data.Services;

public record BillSyncResult(int BillsChecked, int Added, int Removed)
{
    public bool Changed => Added > 0 || Removed > 0;
}

public interface IBillCashFlowSyncService
{
    /// <summary>Bring one bill's projected cash-flow entries in line with its schedule.</summary>
    Task<BillSyncResult> SyncAsync(Bill bill, int userId);

    /// <summary>Sync every bill the user has (inactive ones get their future auto-generated entries removed).</summary>
    Task<BillSyncResult> SyncAllAsync(int userId);
}

/// <summary>
/// Reconciles a bill's projected cash-flow entries against its schedule by diffing rather than
/// delete-and-regenerate, so nothing the user has acted on is lost:
/// - Paid from a bank account: one Bill entry per scheduled date from the period after the last recorded occurrence
///   (never before today) out to the horizon.
/// - Charged to a card that pays off its charges monthly: one CardCharge entry per card due date, on the account that
///   pays the card, for the charges that statement covers (see <see cref="Debt.CardPaymentDateFor"/>). Charges count
///   from when the bill moved to the card; due dates already cleared or skipped aren't regenerated.
/// - Removed: auto-generated entries (projected, not manual, not submitted) dated today or later that don't
///   match — wrong date, account, amount, name or auto-draft flag, a duplicate, or the bill is inactive/unlinked.
/// - Never touched: past-dated entries (pending items still to be cleared or skipped), submitted entries,
///   and manual overrides. A manual/submitted entry near a scheduled date counts as that date's payment
///   (it's usually the same payment moved by the user), so it isn't duplicated.
/// - Added: scheduled dates left with no entry.
/// </summary>
public class BillCashFlowSyncService(
    IBillRepository billRepo, ICashFlowRepository cfRepo, BillProjectionService projection,
    IDebtRepository debtRepo, IDebtGroupRepository groupRepo) : IBillCashFlowSyncService
{
    private const int HorizonMonths = 12;

    public async Task<BillSyncResult> SyncAllAsync(int userId)
    {
        var bills = (await billRepo.GetAllAsync(userId, activeOnly: false)).ToList();
        int added = 0, removed = 0;
        foreach (var bill in bills)
        {
            var r = await SyncAsync(bill, userId);
            added += r.Added;
            removed += r.Removed;
        }
        return new BillSyncResult(bills.Count, added, removed);
    }

    public async Task<BillSyncResult> SyncAsync(Bill bill, int userId)
    {
        var today = DateOnly.FromDateTime(DateTime.Today);

        // Paid straight from a bank account.
        var startFrom = bill.NextFromAfterLastOccurrence(bill.LastOccurrenceDueDate, today);
        if (startFrom < today) startFrom = today;
        var bankExpected = new Dictionary<DateOnly, decimal>();
        if (bill.IsActive && bill.BankAccountId.HasValue && !bill.IsChargedToCard)
            foreach (var d in projection.GetOccurrenceDates(bill, startFrom, today.AddMonths(HorizonMonths)))
                bankExpected[d] = bill.Amount;
        var bank = await ReconcileAsync(bill, userId, TransactionCategory.Bill, bankExpected, bill.BankAccountId,
            Description(bill), bill.PaymentMethod == DebtPaymentMethod.AutoDraft, startFrom, bill.HalfPeriodDays);

        // Charged to a card: paid off from the card's bank account on its due date.
        var cardExpected = new Dictionary<DateOnly, decimal>();
        Debt? card = null;
        int? cardAccountId = null;
        if (bill.IsActive && bill.DebtId is { } debtId && await debtRepo.GetByIdAsync(debtId, userId) is { } debt)
        {
            card = debt;
            cardAccountId = debt.BankAccountId
                ?? (debt.GroupId is { } gid ? (await groupRepo.GetByIdAsync(gid, userId))?.BankAccountId : null);
            if (debt.PayOffChargesMonthly && cardAccountId.HasValue)
                cardExpected = CardPayoffs(bill, debt, today);
        }
        var cardResult = await ReconcileAsync(bill, userId, TransactionCategory.CardCharge, cardExpected, cardAccountId,
            card is null ? Description(bill) : CardDescription(bill, card), card?.PaymentMethod == DebtPaymentMethod.AutoDraft,
            today, 15);

        return new BillSyncResult(1, bank.Added + cardResult.Added, bank.Removed + cardResult.Removed);
    }

    /// <summary>
    /// Card due date → amount of this bill's charges that statement covers, for due dates from today to the horizon.
    /// Charges before the bill moved to the card were paid from the bank; due dates already cleared are skipped.
    /// </summary>
    public Dictionary<DateOnly, decimal> CardPayoffs(Bill bill, Debt card, DateOnly today)
    {
        var result = new Dictionary<DateOnly, decimal>();
        var horizon = today.AddMonths(HorizonMonths);
        // Two months back is enough to reach every charge whose card payment is still to come.
        var from = bill.CardChargesFrom ?? today;
        if (from < today.AddDays(-62)) from = today.AddDays(-62);
        foreach (var charge in projection.GetOccurrenceDates(bill, from, horizon))
        {
            var pay = card.CardPaymentDateFor(charge);
            if (pay < today || pay > horizon) continue;
            if (bill.CardPaidThrough is { } paid && pay <= paid) continue;
            result[pay] = result.GetValueOrDefault(pay) + bill.Amount;
        }
        return result;
    }

    private async Task<(int Added, int Removed)> ReconcileAsync(
        Bill bill, int userId, TransactionCategory category, Dictionary<DateOnly, decimal> expected, int? accountId,
        string description, bool isAutoDraft, DateOnly claimFrom, int tolerance)
    {
        var today = DateOnly.FromDateTime(DateTime.Today);
        var unclaimed = expected.Keys.ToHashSet();
        var existing = (await cfRepo.GetForSourceAsync(bill.Id, userId, category)).ToList();
        var removed = 0;

        // Auto-generated future entries: keep exact matches (first one per date), delete everything else.
        foreach (var t in existing.Where(t => IsAutoGenerated(t) && t.TransactionDate >= today))
        {
            var matches = t.BankAccountId == accountId
                          && expected.TryGetValue(t.TransactionDate, out var amount) && t.Amount == -amount
                          && t.Description == description
                          && t.IsAutoDraft == isAutoDraft
                          && unclaimed.Remove(t.TransactionDate);
            if (!matches)
            {
                await cfRepo.DeleteAsync(t.Id, userId);
                removed++;
            }
        }

        // Entries the user has acted on (manual or submitted) claim the nearest scheduled date within half a period.
        // Only ones in the projected range count — earlier ones belong to periods already recorded or past due.
        foreach (var t in existing.Where(t => !IsAutoGenerated(t) && t.TransactionDate >= claimFrom))
        {
            var nearest = unclaimed
                .Where(d => Math.Abs(d.DayNumber - t.TransactionDate.DayNumber) <= tolerance)
                .OrderBy(d => Math.Abs(d.DayNumber - t.TransactionDate.DayNumber))
                .Cast<DateOnly?>()
                .FirstOrDefault();
            if (nearest.HasValue) unclaimed.Remove(nearest.Value);
        }

        if (accountId is not { } account || unclaimed.Count == 0) return (0, removed);
        var toAdd = unclaimed.OrderBy(d => d).Select(d => new CashFlowTransaction
        {
            UserId = userId,
            BankAccountId = account,
            TransactionDate = d,
            Description = description,
            Amount = -expected[d],
            Category = category,
            ReferenceId = bill.Id,
            IsProjected = true,
            IsAutoDraft = isAutoDraft
        }).ToList();
        await cfRepo.BulkInsertProjectedAsync(toAdd);
        return (toAdd.Count, removed);
    }

    private static string Description(Bill bill) => $"Bill: {bill.Name}";

    private static string CardDescription(Bill bill, Debt card) => $"Bill: {bill.Name} (via {card.Name})";

    private static bool IsAutoGenerated(CashFlowTransaction t) => t.IsProjected && !t.IsManualOverride && !t.IsSubmitted;
}
