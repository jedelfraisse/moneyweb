using MoneyWeb.Data.Models;
using MoneyWeb.Data.Repositories.Interfaces;

namespace MoneyWeb.Data.Services;

public class DebtProjectionService : IDebtProjectionService
{
    private const int HorizonMonths = 36;

    /// <summary>How far apart a user-handled payment and a generated one can be and still be the same period's.</summary>
    private const int HalfMonthDays = 15;

    private readonly IDebtRepository _debtRepo;
    private readonly IDebtGroupRepository _groupRepo;
    private readonly ICashFlowRepository _cfRepo;
    private readonly DebtPayoffService _payoffSvc;
    private readonly IIncomeRepository _incomeRepo;

    public DebtProjectionService(
        IDebtRepository debtRepo,
        IDebtGroupRepository groupRepo,
        ICashFlowRepository cfRepo,
        DebtPayoffService payoffSvc,
        IIncomeRepository incomeRepo)
    {
        _debtRepo = debtRepo;
        _groupRepo = groupRepo;
        _cfRepo = cfRepo;
        _payoffSvc = payoffSvc;
        _incomeRepo = incomeRepo;
    }

    public async Task PushDebtAsync(int debtId, int userId)
    {
        var debt = await _debtRepo.GetByIdAsync(debtId, userId);
        if (debt is null) return;

        if (debt.GroupId.HasValue)
            await PushGroupAsync(debt.GroupId.Value, userId);
        else
            await PushUngroupedAsync(debt, userId);
    }

    public async Task PushGroupAsync(int groupId, int userId, bool includeManualOverrides = false)
    {
        var group = await _groupRepo.GetWithDebtsAsync(groupId, userId);
        if (group is null) return;

        var effectiveBanks = group.Debts.ToDictionary(
            d => d.Id,
            d => d.BankAccountId ?? group.BankAccountId);

        if (!effectiveBanks.Values.Any(id => id.HasValue)) return;

        // Per debt rather than per group, so rows a debt got before joining this group (ungrouped or another
        // group) are replaced too instead of lingering beside the new schedule as duplicates.
        foreach (var d in group.Debts)
            await DeleteUpcomingGeneratedAsync(d.Id, userId, includeManualOverrides);

        var result = _payoffSvc.Calculate(group.Debts, group.MonthlyBudget);
        var cutoff = DateOnly.FromDateTime(DateTime.Today.AddMonths(HorizonMonths));
        var schedule = result.ForStrategy(group.Strategy).PaymentSchedule
            .Where(p => p.Date <= cutoff);

        var autoDraftDebts = group.Debts.ToDictionary(
            d => d.Id,
            d => d.PaymentMethod == DebtPaymentMethod.AutoDraft);

        var transactions = schedule
            .Where(p => effectiveBanks.TryGetValue(p.DebtId, out var bid) && bid.HasValue)
            .Select(p => new CashFlowTransaction
            {
                UserId = userId,
                BankAccountId = effectiveBanks[p.DebtId]!.Value,
                TransactionDate = p.Date,
                Description = $"Debt Payment: {p.DebtName}",   // amount below already includes any fees
                Amount = -(p.Amount + p.FeesAmount),
                Category = TransactionCategory.DebtPayment,
                ReferenceId = p.DebtId,
                DebtGroupId = groupId,
                IsProjected = true,
                IsManualOverride = false,
                IsAutoDraft = autoDraftDebts.TryGetValue(p.DebtId, out var isAuto) && isAuto,
                GeneratedByStrategy = group.Strategy
            });

        var today = DateOnly.FromDateTime(DateTime.Today);
        var renewals = group.Debts
            .Where(d => d.HasRenewal && effectiveBanks.GetValueOrDefault(d.Id) is not null)
            .SelectMany(d => RenewalRows(d, effectiveBanks[d.Id]!.Value, userId, groupId, group.Strategy, today, cutoff));

        await _cfRepo.BulkInsertProjectedAsync(await SkipPeriodsUserHandledAsync(transactions.Concat(renewals), userId));
    }

    public async Task SchedulePaymentAsync(CashFlowTransaction payment)
    {
        if (!payment.IsExtraPayment && payment.ReferenceId is { } debtId)
        {
            var replaced = (await _cfRepo.GetForSourceAsync(debtId, payment.UserId, TransactionCategory.DebtPayment))
                .Where(t => t.IsProjected && !t.IsManualOverride && !t.IsSubmitted && !t.IsExtraPayment
                            && Math.Abs(t.TransactionDate.DayNumber - payment.TransactionDate.DayNumber) <= HalfMonthDays)
                .OrderBy(t => Math.Abs(t.TransactionDate.DayNumber - payment.TransactionDate.DayNumber))
                .FirstOrDefault();
            if (replaced is not null)
                await _cfRepo.DeleteAsync(replaced.Id, payment.UserId);
        }
        await _cfRepo.InsertScheduledPaymentAsync(payment);
    }

    public async Task ClearPaymentAsync(CashFlowTransaction payment, int userId)
    {
        if (payment.ReferenceId is { } debtId && !payment.IsExtraPayment)
            await _debtRepo.UpdateLastPaymentAsync(debtId, userId, payment.TransactionDate);
        // A principal-only payment goes entirely to principal, so the balance drops by all of it. Regular payments are
        // part interest — the balance is updated from the statement — and escrow or other extras don't touch it.
        if (payment.ReferenceId is { } principalDebtId && payment.IsExtraPayment
            && (payment.ExtraPaymentKind ?? ExtraPaymentKind.Principal) == ExtraPaymentKind.Principal)
            await _debtRepo.ReduceBalanceAsync(principalDebtId, userId, Math.Abs(payment.Amount));
        await _cfRepo.DeleteAsync(payment.Id, userId);
        if (payment.ReferenceId is { } id)
            await PushDebtAsync(id, userId);
    }

    private async Task PushUngroupedAsync(Debt debt, int userId)
    {
        // Clear first: a debt that just left a group may have no bank account now, and its old rows must still go.
        await DeleteUpcomingGeneratedAsync(debt.Id, userId, includeManualOverrides: false);

        // Paid per paycheck: a payment on each of the income's paydays, from the account the paycheck lands in.
        if (debt.PaysPerPaycheck
            && (await _incomeRepo.GetByIdAsync(debt.PerPaycheckIncomeId!.Value, userId)) is { IsActive: true } income
            && (income.BankAccountId ?? debt.BankAccountId) is { } payFrom)
        {
            var today = DateOnly.FromDateTime(DateTime.Today);
            var rows = PerPaycheckSchedule(debt, income, today, today.AddMonths(HorizonMonths))
                .Select(p => new CashFlowTransaction
                {
                    UserId = userId,
                    BankAccountId = payFrom,
                    TransactionDate = p.Date,
                    Description = $"Debt Payment: {debt.Name} ({income.Name} check)",
                    Amount = -p.Amount,
                    Category = TransactionCategory.DebtPayment,
                    ReferenceId = debt.Id,
                    IsProjected = true,
                    IsAutoDraft = debt.PaymentMethod == DebtPaymentMethod.AutoDraft,
                    GeneratedByStrategy = PayoffStrategy.MinimumOnly
                });
            await _cfRepo.BulkInsertProjectedAsync(await SkipPeriodsUserHandledAsync(rows, userId, sameDayOnly: true));
            return;
        }

        if (!debt.BankAccountId.HasValue) return;

        var result = _payoffSvc.Calculate([debt], debt.MinimumPayment);
        var minOnly = result.ForStrategy(PayoffStrategy.MinimumOnly);
        if (minOnly.NeverPaysOff) return;

        var cutoff = DateOnly.FromDateTime(DateTime.Today.AddMonths(HorizonMonths));
        var transactions = minOnly.PaymentSchedule
            .Where(p => p.Date <= cutoff)
            .Select(p => new CashFlowTransaction
            {
                UserId = userId,
                BankAccountId = debt.BankAccountId!.Value,
                TransactionDate = p.Date,
                Description = $"Debt Payment: {p.DebtName}",   // amount below already includes any fees
                Amount = -(p.Amount + p.FeesAmount),
                Category = TransactionCategory.DebtPayment,
                ReferenceId = p.DebtId,
                DebtGroupId = null,
                IsProjected = true,
                IsManualOverride = false,
                IsAutoDraft = debt.PaymentMethod == DebtPaymentMethod.AutoDraft,
                GeneratedByStrategy = PayoffStrategy.MinimumOnly
            });

        var renewals = RenewalRows(debt, debt.BankAccountId.Value, userId, null, PayoffStrategy.MinimumOnly,
            DateOnly.FromDateTime(DateTime.Today), cutoff);

        await _cfRepo.BulkInsertProjectedAsync(await SkipPeriodsUserHandledAsync(transactions.Concat(renewals), userId));
    }

    /// <summary>
    /// An installment plan's payments for the terms after this one (see <see cref="Debt.RenewalSchedule"/>), so cash flow
    /// keeps the cost after the current balance is paid off. Each is the installment plus the fees due with it.
    /// </summary>
    private static IEnumerable<CashFlowTransaction> RenewalRows(Debt debt, int bankAccountId, int userId, int? groupId,
        PayoffStrategy strategy, DateOnly today, DateOnly cutoff) =>
        debt.RenewalSchedule(today, cutoff).Select(p => new CashFlowTransaction
        {
            UserId = userId,
            BankAccountId = bankAccountId,
            TransactionDate = p.Date,
            Description = $"Debt Payment: {debt.Name} (term from {p.TermStart:MMM d, yyyy})",
            Amount = -(p.Amount + p.Fees),
            Category = TransactionCategory.DebtPayment,
            ReferenceId = debt.Id,
            DebtGroupId = groupId,
            IsProjected = true,
            IsManualOverride = false,
            IsAutoDraft = debt.PaymentMethod == DebtPaymentMethod.AutoDraft,
            GeneratedByStrategy = strategy
        });

    /// <summary>
    /// Remove a debt's generated payments dated today or later. Past-dated pending payments stay: they were never
    /// cleared or skipped, so they're still outstanding and keep counting against the balance until the user acts
    /// on them (as on the Transactions page and for bills). The new schedule only starts from today.
    /// </summary>
    private async Task DeleteUpcomingGeneratedAsync(int debtId, int userId, bool includeManualOverrides)
    {
        var today = DateOnly.FromDateTime(DateTime.Today);
        var rows = (await _cfRepo.GetForSourceAsync(debtId, userId, TransactionCategory.DebtPayment))
            .Where(t => t.IsProjected && t.TransactionDate >= today
                        && (includeManualOverrides || (!t.IsManualOverride && !t.IsSubmitted)));
        foreach (var t in rows)
            await _cfRepo.DeleteAsync(t.Id, userId);
    }

    /// <summary>
    /// Rows the user has moved, edited or submitted survive regeneration on purpose — but each one still stands for
    /// a scheduled payment. Drop the generated payment nearest each such row (within half a month) so the period
    /// isn't paid twice in cash flow. Extra payments are the exception: they're on top of that period's payment.
    /// </summary>
    /// <param name="sameDayOnly">Payments are closer together than a month (per paycheck): a kept row only stands for a
    /// generated one within a few days.</param>
    private async Task<List<CashFlowTransaction>> SkipPeriodsUserHandledAsync(IEnumerable<CashFlowTransaction> generated, int userId,
        bool sameDayOnly = false)
    {
        var window = sameDayOnly ? 3 : HalfMonthDays;
        var result = generated.ToList();
        foreach (var debtId in result.Select(t => t.ReferenceId!.Value).Distinct().ToList())
        {
            var kept = (await _cfRepo.GetForSourceAsync(debtId, userId, TransactionCategory.DebtPayment))
                .Where(t => t.IsProjected && !t.IsExtraPayment && (t.IsManualOverride || t.IsSubmitted));
            foreach (var k in kept)
            {
                var nearest = result
                    .Where(t => t.ReferenceId == debtId && Math.Abs(t.TransactionDate.DayNumber - k.TransactionDate.DayNumber) <= window)
                    .OrderBy(t => Math.Abs(t.TransactionDate.DayNumber - k.TransactionDate.DayNumber))
                    .FirstOrDefault();
                if (nearest is not null) result.Remove(nearest);
            }
        }
        return result;
    }

    /// <summary>
    /// Whether a due date picked in the past on the debt form is a payment still owed: before today, not already paid
    /// (the last payment is before it), and not a debt paid per paycheck (those follow the paydays). The form keeps only
    /// the day of the month, so without this the missed payment would just disappear behind next month's.
    /// </summary>
    public static bool IsOwedPastPayment(Debt debt, DateOnly dueDate, DateOnly today) =>
        dueDate != default && dueDate < today && !debt.PaysPerPaycheck
        && (debt.LastPaymentDate is not { } paid || paid < dueDate);

    /// <summary>
    /// When a past-due debt paid per paycheck is current again. Lenders put payments toward the oldest amount due, so
    /// it's caught up on the first payday when everything paid so far covers the past due plus each regular payment
    /// due by then (one a month on the due day). Null: not past due, no due day, or not within 5 years.
    /// </summary>
    public static DateOnly? CaughtUpBy(Debt debt, Income income, DateOnly today)
    {
        if (debt.PastDueAmount is not > 0 || debt.PaymentDayOfMonth is not int dueDay) return null;
        var schedule = PerPaycheckSchedule(debt, income, today, today.AddYears(5));
        // The next due day after today (or after a payment already made for it), like Debt.NextPaymentDate.
        var from = debt.LastPaymentDate is { } paidOn && paidOn >= today ? paidOn.AddDays(1) : today;
        var firstDue = new DateOnly(from.Year, from.Month, Math.Min(dueDay, DateTime.DaysInMonth(from.Year, from.Month)));
        if (firstDue < from) firstDue = NextMonthDay(firstDue, dueDay);
        decimal paid = 0;
        foreach (var (date, amount) in schedule)
        {
            paid += amount;
            var duesByThen = 0;
            for (var due = firstDue; due <= date; due = NextMonthDay(due, dueDay)) duesByThen++;
            if (paid >= debt.PastDueAmount.Value + debt.MinimumPayment * duesByThen) return date;
        }
        return null;
    }

    private static DateOnly NextMonthDay(DateOnly from, int day)
    {
        var next = from.AddMonths(1);
        return new DateOnly(next.Year, next.Month, Math.Min(day, DateTime.DaysInMonth(next.Year, next.Month)));
    }

    /// <summary>
    /// Rough payoff of a debt two ways, for comparing on the form: paying per paycheck (as scheduled) and paying the
    /// monthly payment (interest added monthly). Null date: not paid off within 50 years (the payment doesn't cover
    /// the interest).
    /// </summary>
    public static (DateOnly? PerPaycheckDone, decimal PerPaycheckTotal, DateOnly? MonthlyDone, decimal MonthlyTotal) ComparePayoff(
        Debt debt, Income income, DateOnly today)
    {
        var horizon = today.AddYears(50);
        var schedule = PerPaycheckSchedule(debt, income, today, horizon);
        var perPaycheckDone = schedule.Count > 0 && schedule[^1].Amount < debt.PerPaycheckAmount ? schedule[^1].Date : (DateOnly?)null;

        decimal balance = debt.Balance, total = 0;
        DateOnly? monthlyDone = null;
        for (var month = 1; month <= 600 && debt.MinimumPayment > 0; month++)
        {
            balance += Math.Round(balance * debt.InterestRate / 12, 2);
            var pay = Math.Min(debt.MinimumPayment, balance);
            total += pay;
            balance -= pay;
            if (balance <= 0) { monthlyDone = today.AddMonths(month); break; }
        }
        return (perPaycheckDone, schedule.Sum(p => p.Amount), monthlyDone, total);
    }

    /// <summary>
    /// The payments for a debt paid per paycheck: the fixed amount on each of the income's paydays (extra paychecks
    /// too) from its next one through <paramref name="to"/>. Interest builds day by day on what's left (simple daily
    /// interest at the debt's rate), and the last payment is just what's left when it pays off.
    /// </summary>
    public static List<(DateOnly Date, decimal Amount)> PerPaycheckSchedule(Debt debt, Income income, DateOnly today, DateOnly to)
    {
        var result = new List<(DateOnly, decimal)>();
        if (debt.PerPaycheckAmount is not > 0 || debt.Balance <= 0) return result;
        var amount = debt.PerPaycheckAmount.Value;
        var balance = debt.Balance;
        var dailyRate = debt.InterestRate / 365m;
        var last = today;
        var probe = new Income { NextPaymentDate = income.NextPaymentDate, Frequency = income.Frequency };
        for (var guard = 0; probe.NextPaymentDate <= to && guard < 3000 && balance > 0; guard++)
        {
            var date = probe.NextPaymentDate;
            if (date > last) balance += Math.Round(balance * dailyRate * (date.DayNumber - last.DayNumber), 2);
            last = date > last ? date : last;
            var pay = Math.Min(amount, balance);
            result.Add((date, pay));
            balance -= pay;
            probe.NextPaymentDate = probe.AdvancePaymentDate();
        }
        return result;
    }
}
