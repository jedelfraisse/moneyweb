using MoneyWeb.Data.Models;
using MoneyWeb.Data.Repositories.Interfaces;

namespace MoneyWeb.Data.Services;

public enum ObligationKind { Bill, Debt, SinkingFund, CardPayoff,
    /// <summary>A checking account's spending budget: the Spending envelope each check fills (SourceId is the account).</summary>
    Spending }

/// <summary>Whether a paycheck pays its share of an obligation now, or sets the share aside for the due date.</summary>
public enum PlanAction { PayNow, SetAside }

/// <summary>Something income has to cover every month: a bill, a debt payment, a sinking-fund contribution, or the
/// payoff of a bill charged to a card.</summary>
/// <param name="MoveToAccountId">Set when it's paid from a set-aside account: each paycheck moves its share there on
/// payday instead of keeping it in the account it lands in.</param>
/// <param name="PaidFromIncomeIds">Only these incomes' paychecks carry it, shared among them by size. Null or empty:
/// every paycheck, shared by size.</param>
/// <param name="PerPaycheck">A fixed amount paid on every paycheck of the (one) income in PaidFromIncomeIds, extra
/// paychecks included — a debt paid per paycheck. Monthly is then that amount × the income's regular paychecks.</param>
public record Obligation(ObligationKind Kind, int SourceId, string Name, decimal Monthly, PlanAction Action, DateOnly? NextDue,
    int? MoveToAccountId = null, IReadOnlyCollection<int>? PaidFromIncomeIds = null, decimal? PerPaycheck = null);

/// <summary>One expected paycheck. An extra paycheck is one beyond the regular count for its month (a bi-weekly
/// third, a weekly fifth, a yearly bonus): the plan doesn't count on it monthly. By default it shares its month's
/// bills with that month's other checks; when its income keeps extras free, all of it is free for debt or a buffer.</summary>
/// <param name="IncomeId">The income it comes from (0 when built by hand).</param>
/// <param name="BankAccountId">The account it lands in.</param>
/// <param name="ExtraSharesBills">An extra check that splits its month's bills like a regular one.</param>
/// <param name="IsOneTime">A one-off check from an income (a bonus, a reimbursement; <see cref="CashFlowTransaction.IsOneOffCheck"/>)
/// that hasn't come in yet: free (no bills), and nothing else in the plan counts on it: other checks' cash checks, pay
/// windows and the money brought over leave it out. Once it's cleared it's part of the balance.</param>
public record Paycheck(DateOnly Date, string IncomeName, decimal Amount, bool IsExtra, int IncomeId = 0, int? BankAccountId = null,
    bool ExtraSharesBills = false, bool IsOneTime = false)
{
    /// <summary>An extra check kept free: it carries no share of the bills.</summary>
    public bool IsFree => IsExtra && !ExtraSharesBills;
}

/// <summary>
/// What each paycheck's share of the month is measured against: the month's checks from the incomes in the plan.
/// Usually that's the planned monthly income; in a month with an extra check that shares the bills (a bi-weekly
/// third, a bonus), it's more, so every check that month carries a little less.
/// </summary>
public sealed class IncomeBasis(IEnumerable<Income> incomes)
{
    private readonly List<Income> _incomes = incomes.Where(i => i.EstimatedAmount > 0).ToList();

    /// <summary>The regular monthly amount of these incomes (all of them when null): what the plan counts on.</summary>
    public decimal Planned(IReadOnlyCollection<int>? ids = null) =>
        Of(ids).Sum(i => i.EstimatedAmount * PaycheckPlanService.PlannedPaychecksPerMonth(i.Frequency));

    /// <summary>What these incomes (all of them when null) pay in <paramref name="date"/>'s month in checks that
    /// carry bills: regular ones, plus extra ones that share the bills.</summary>
    public decimal MonthTotal(DateOnly date, IReadOnlyCollection<int>? ids = null) =>
        Of(ids).Sum(i => i.EstimatedAmount * CountedChecks(i, date.Year, date.Month));

    private IEnumerable<Income> Of(IReadOnlyCollection<int>? ids) => ids is null ? _incomes : _incomes.Where(i => ids.Contains(i.Id));

    /// <summary>The income's checks in a month that carry bills.</summary>
    public static int CountedChecks(Income i, int year, int month)
    {
        var all = ChecksInMonth(i, year, month);
        return i.ExtraChecksShareBills ? all : Math.Min(all, PaycheckPlanService.PlannedPaychecksPerMonth(i.Frequency));
    }

    /// <summary>How many checks the income pays in a month, from its pay schedule.</summary>
    public static int ChecksInMonth(Income i, int year, int month)
    {
        switch (i.Frequency)
        {
            case IncomeFrequency.Weekly or IncomeFrequency.BiWeekly:
                var step = i.Frequency == IncomeFrequency.Weekly ? 7 : 14;
                var first = new DateOnly(year, month, 1);
                var last = first.AddMonths(1).AddDays(-1);
                var offset = ((i.NextPaymentDate.DayNumber - first.DayNumber) % step + step) % step;
                var firstPayday = first.DayNumber + offset;
                return firstPayday > last.DayNumber ? 0 : (last.DayNumber - firstPayday) / step + 1;
            case IncomeFrequency.SemiMonthly: return 2;
            case IncomeFrequency.Yearly: return i.NextPaymentDate.Month == month ? 1 : 0;
            default: return 1;
        }
    }
}

/// <summary>One payday transfer to a set-aside account: the paycheck's share of the bills paid from it, rounded up,
/// plus any catch-up the account needs to have enough on a due date coming before set-asides have built up.</summary>
/// <param name="Uncovered">Set when even the whole paycheck isn't enough: what the account will still be short, on
/// <paramref name="UncoveredDate"/>, with no later paycheck in time to make it up. Needs arrangements.</param>
public record PlannedMove(int IncomeId, string IncomeName, int FromAccountId, DateOnly Date, int AccountId, decimal Amount, decimal CatchUp,
    decimal Uncovered = 0, DateOnly? UncoveredDate = null)
{
    /// <summary>The paycheck lands in the reserve account itself: the money is reserved there, nothing is transferred.</summary>
    public bool IsReserve => FromAccountId == AccountId;
}

/// <summary>The money reserved for big bills in an account marked "Reserve big bills here" (no transfers).</summary>
/// <param name="Opening">Reserved today: what the account's balance must hold for upcoming big bills that the
/// paychecks' shares won't cover in time (never more than the balance).</param>
/// <param name="Added">What each payday reserves (its share plus any catch-up), including money moved in from
/// paychecks that land elsewhere.</param>
/// <param name="ReleasedBy">The cash-flow entries that pay the reserved bills: paying one releases its amount.</param>
public record AccountReserve(int AccountId, decimal Opening, IReadOnlyList<ReserveEntry> Added,
    IReadOnlySet<(TransactionCategory Category, int ReferenceId)> ReleasedBy)
{
    public bool Releases(CashFlowTransaction t) =>
        t.Amount < 0 && !t.IsExtraPayment && t.ReferenceId is { } r && ReleasedBy.Contains((t.Category, r));
}

public record ReserveEntry(DateOnly Date, string Description, decimal Amount);

/// <summary>A paycheck that can't cover a payment from a set-aside account, even moving all of it.</summary>
public record MoveShortfall(int AccountId, decimal Short, DateOnly Date);

/// <summary>A set-aside account's balance and its other pending cash flow (bills, payments, transfers the user kept).</summary>
/// <param name="IsReserve">An account marked "Reserve big bills here": Balance is the whole account's, Flows only the
/// reserved bills; the plan works out how much of the balance is reserved.</param>
public record SetAsideCash(decimal Balance, IReadOnlyList<(DateOnly Date, decimal Amount)> Flows, bool IsReserve = false);

public record PlanLine(Obligation Obligation, decimal Amount);

/// <param name="CashLimit">Most cash flow allows spending from this paycheck: the lowest projected checking/savings
/// total from its payday until the paycheck after the next one (never below zero). Null when there are no accounts.</param>
/// <param name="LowPointDate">When that lowest balance happens.</param>
/// <param name="LowPointBalance">The lowest projected balance itself, after earlier paychecks' spending (can be negative).</param>
/// <param name="EarlierSpending">What earlier paychecks' cards say can be spent; assumed spent when checking this one,
/// so every card's amount can be spent together.</param>
/// <param name="PlannedMoves">The payday transfers as cash flow has them (with any catch-up). Null: worked out from the
/// lines alone.</param>
/// <param name="CouldMove">See <see cref="Movable"/>.</param>
/// <param name="BroughtOver">Money already in the spending accounts before the first payday, not needed for anything
/// due before it, given to this check: it covers what the check alone can't, and any left over goes to the first check.</param>
public record PaycheckAllocation(Paycheck Paycheck, decimal ShareOfMonth, IReadOnlyList<PlanLine> Lines,
    decimal? CashLimit = null, DateOnly? LowPointDate = null, decimal? LowPointBalance = null, decimal EarlierSpending = 0,
    IReadOnlyList<(int AccountId, decimal Amount)>? PlannedMoves = null, IReadOnlyList<MoveShortfall>? MoveShortfalls = null,
    decimal BroughtOver = 0, IReadOnlyList<CashLine>? CouldMove = null)
{
    /// <summary>When the check is short or has to hold money back: payments the user makes themselves, coming up before
    /// the low point (or, when short, before the next check), that could move to a later date if they wouldn't be late.</summary>
    public IReadOnlyList<CashLine> Movable => CouldMove ?? [];

    /// <summary>Payments from set-aside accounts this paycheck can't cover even by moving all of it.</summary>
    public IReadOnlyList<MoveShortfall> Shortfalls => MoveShortfalls ?? [];

    public decimal PayNowTotal => Lines.Where(l => l.Obligation.Action == PlanAction.PayNow).Sum(l => l.Amount);

    /// <summary>This check's share of the spending budget: the Spending envelope it fills.</summary>
    public decimal SpendingShare => Lines.Where(l => l.Obligation.Kind == ObligationKind.Spending).Sum(l => l.Amount);
    public decimal SetAsideTotal => Lines.Where(l => l.Obligation.Action == PlanAction.SetAside).Sum(l => l.Amount);

    /// <summary>What to move to each set-aside account on payday: one lump sum, this paycheck's share of the bills
    /// paid from it, rounded up to whole dollars (easy to set up as a repeating transfer, and a small cushion), plus
    /// any catch-up.</summary>
    public IReadOnlyList<(int AccountId, decimal Amount)> Moves => PlannedMoves ?? Lines
        .Where(l => l.Obligation.MoveToAccountId is not null)
        .GroupBy(l => l.Obligation.MoveToAccountId!.Value)
        .Select(g => (g.Key, RoundUpMove(g.Sum(l => l.Amount))))
        .ToList();

    /// <summary>This paycheck's share of the bills paid from a set-aside account.</summary>
    public decimal ShareMovedTo(int accountId) => Lines.Where(l => l.Obligation.MoveToAccountId == accountId).Sum(l => l.Amount);

    /// <summary>What the move to an account adds on top of the rounded-up share, so the account has enough for a bill
    /// due before set-asides have built up.</summary>
    public decimal CatchUpTo(int accountId) =>
        Math.Max(0, Moves.Where(m => m.AccountId == accountId).Sum(m => m.Amount) - RoundUpMove(ShareMovedTo(accountId)));

    /// <summary>What the moves take beyond the shares of the bills: rounding cents and catch-up. That goes to the
    /// set-aside account too, so it isn't spendable.</summary>
    public decimal MoveExtra => Moves.Sum(m => m.Amount - ShareMovedTo(m.AccountId));

    public static decimal RoundUpMove(decimal amount) => Math.Ceiling(amount);

    /// <summary>What the plan leaves of the paycheck (plus any money brought over) after its share of every bill and
    /// debt — once set-asides have built up. For gas, groceries and the rest. Negative: short even so.</summary>
    public decimal SafeToSpend => Paycheck.Amount + BroughtOver - PayNowTotal - SetAsideTotal - MoveExtra;
    /// <summary>What can actually be spent from this paycheck now: the plan's amount, capped by what cash flow allows
    /// (bills coming out before later paychecks may need part or all of it while set-asides are still building up).</summary>
    public decimal Spendable => CashLimit is { } cash && cash < SafeToSpend ? cash : SafeToSpend;

    /// <summary>How much of the plan's safe-to-spend has to be held back for the bills cash flow shows coming.</summary>
    public decimal HeldBack => Math.Max(0, SafeToSpend - Spendable);
}

/// <summary>A set-aside account and whether it will have enough for the bills paid from it.</summary>
/// <param name="LowBalance">Lowest projected balance (with the payday transfers) over the plan's horizon; negative
/// means a bill will find it short — set-asides haven't built up yet, so move the difference now.</param>
/// <param name="ComingOut">Bills and payments from this account in the next month.</param>
/// <param name="IsReserve">An account marked "Reserve big bills here": Balance is what's reserved now, not the account's
/// balance, and the low point is the reserve's.</param>
public record SetAsideAccountStatus(int AccountId, string Name, decimal Balance, DateOnly LowDate, decimal LowBalance,
    IReadOnlyList<CashLine> ComingOut, bool IsReserve = false)
{
    public decimal Short => Math.Max(0, -LowBalance);
}

/// <summary>A pending cash-flow entry on a checking/savings account.</summary>
/// <param name="Movable">A payment the user makes themselves (not an auto-draft, not submitted yet): its date is theirs
/// to change.</param>
public record CashLine(DateOnly Date, string Account, string Description, decimal Amount, TransactionCategory Category,
    bool Movable = false)
{
    /// <summary>Whether a cash-flow entry is a payment the user makes and hasn't sent yet, so it could move to another day.</summary>
    public static bool IsMovable(CashFlowTransaction t) =>
        t.Amount < 0 && !t.IsAutoDraft && !t.IsSubmitted
        && t.Category is TransactionCategory.Bill or TransactionCategory.DebtPayment or TransactionCategory.CardCharge;
}

public class PaycheckPlan
{
    public DateOnly Today { get; init; }

    /// <summary>Monthly income the plan counts on: each included source × its regular paychecks per month (extra ones excluded).</summary>
    public decimal PlannedMonthlyIncome { get; init; }
    public IReadOnlyList<Obligation> Obligations { get; init; } = [];
    public decimal MonthlyObligations => Obligations.Sum(o => o.Monthly);

    /// <summary>Planned income minus obligations; negative when bills and debts are more than income.</summary>
    public decimal MonthlyLeftOver => PlannedMonthlyIncome - MonthlyObligations;
    public decimal MonthlyShortfall => Math.Max(0, -MonthlyLeftOver);

    public IReadOnlyList<PaycheckAllocation> Paychecks { get; init; } = [];

    /// <summary>Suggested home for extra money: the debt with the highest rate that takes principal-only payments.</summary>
    public Debt? ExtraPrincipalTarget { get; init; }

    public DateOnly? NextPayday { get; init; }

    /// <summary>
    /// The most that can be spent today without any checking/savings balance total dipping below zero before the
    /// paycheck after next, given everything in cash flow (pending bills, payments and income). Null with no accounts.
    /// </summary>
    public decimal? SafeToSpendNow { get; init; }
    public DateOnly? SafeToSpendThrough { get; init; }

    /// <summary>The "keep at least" minimums of the spending accounts: held back from safe to spend.</summary>
    public decimal MinimumsKept { get; init; }
    public bool HasMortgage { get; init; }

    /// <summary>Accounts marked for big bills. Their balance isn't counted as safe to spend.</summary>
    public IReadOnlyList<SetAsideAccountStatus> SetAsideAccounts { get; init; } = [];
    public string AccountName(int id) => SetAsideAccounts.FirstOrDefault(a => a.AccountId == id)?.Name
                                         ?? AccountNames.GetValueOrDefault(id) ?? "the set-aside account";

    /// <summary>Every account's name, for moves into accounts that aren't set-aside ones (savings holding sinking funds).</summary>
    public IReadOnlyDictionary<int, string> AccountNames { get; init; } = new Dictionary<int, string>();

    /// <summary>Bills, debt payments and other money still to come out of checking/savings, from today through
    /// <see cref="SafeToSpendThrough"/> (transfers into savings left out). Overdue ones are dated before today.</summary>
    public IReadOnlyList<CashLine> StillToComeOut { get; init; } = [];
    public decimal StillToComeOutTotal => -StillToComeOut.Sum(l => l.Amount);

    /// <summary>Entries dated before today that are still pending. If they've already happened, clearing them makes
    /// "safe to spend" accurate; left in place, they count as still to come.</summary>
    public IReadOnlyList<CashLine> PendingFromBeforeToday { get; init; } = [];
}

public interface IPaycheckPlanService
{
    Task<PaycheckPlan> GetAsync(int userId, DateOnly today);

    /// <summary>
    /// Regenerates the payday transfers to set-aside accounts in cash flow: for each paycheck, its share of the bills
    /// and debts paid from each set-aside account, moved from the account the paycheck lands in. Entries the user
    /// edited, submitted, cleared or skipped are left alone. Removes them all when no account is marked.
    /// </summary>
    Task PushSetAsideTransfersAsync(int userId);

    /// <summary>What's reserved for big bills in an account marked "Reserve big bills here"; null for other accounts.</summary>
    Task<AccountReserve?> GetReserveAsync(int userId, int accountId, DateOnly today);

    /// <summary>The plan as a timeline (see <see cref="PlanTimeline"/>): every checking and savings account, check by
    /// check, from the plan's own paychecks.</summary>
    Task<PlanTimeline> GetTimelineAsync(int userId, PaycheckPlan plan);

    /// <summary>Puts a suggested move into cash flow for today: out of one account and into the other, as two pending
    /// entries the user clears once the transfer is made.</summary>
    Task AddMoveAsync(int userId, SuggestedMove move, DateOnly date);
}

/// <summary>
/// Spreads every monthly obligation across paychecks in proportion to each paycheck's size (paycheck ÷ planned monthly
/// income), so no single paycheck carries a big bill like the mortgage. Items that accept partial payments are paid a
/// share now; the rest have a share set aside and are paid in full on the due date. What's left is safe to spend.
/// </summary>
public class PaycheckPlanService(
    IIncomeRepository incomeRepo,
    IBillRepository billRepo,
    IDebtRepository debtRepo,
    IDebtGroupRepository groupRepo,
    ISinkingFundRepository fundRepo,
    IBankAccountRepository accountRepo,
    ICashFlowRepository cfRepo,
    ICashFlowActionLogRepository actionLogRepo,
    IUserRepository userRepo,
    DebtPayoffService payoff) : IPaycheckPlanService
{
    private const int HorizonDays = 62;

    public const string TransferOutPrefix = "Set aside for big bills: ";

    /// <summary>What every part of the plan starts from.</summary>
    private record PlanInputs(List<Income> Incomes, HashSet<int> ExcludedIncomeIds, List<Debt> Debts, List<BankAccount> Accounts,
        HashSet<int> SetAsideIds, HashSet<int> ReserveIds, List<Obligation> Obligations, decimal Planned,
        HashSet<int> FundPoolIds, List<SinkingFund> Funds)
    {
        /// <summary>Accounts big bills are planned into: set-aside accounts, reserve-here accounts, and accounts sinking
        /// funds are kept in that no check lands in (see <see cref="FundMoves"/>).</summary>
        public HashSet<int> MoveIds => [.. SetAsideIds, .. ReserveIds, .. FundPoolIds];
    }

    private async Task<PlanInputs> PrepareAsync(int userId, DateOnly today)
    {
        var allIncomes = (await incomeRepo.GetAllAsync(userId, activeOnly: true)).ToList();
        var incomes = allIncomes.Where(i => i.IncludeInPlan).ToList();
        var debts = (await debtRepo.GetAllAsync(userId, activeOnly: true)).ToList();
        var accounts = (await accountRepo.GetAllAsync(userId)).ToList();
        var setAsideIds = SetAsideAccountIds(accounts);
        var reserveIds = ReserveAccountIds(accounts);
        var funds = (await fundRepo.GetAllAsync(userId, activeOnly: true)).ToList();
        var obligations = BuildObligations(today,
            await billRepo.GetAllAsync(userId, activeOnly: true), debts,
            await groupRepo.GetAllAsync(userId),
            funds,
            new HashSet<int>([.. setAsideIds, .. reserveIds]), await incomeRepo.GetPaidFromAsync(userId), allIncomes, accounts);
        return new PlanInputs(incomes, allIncomes.Where(i => !i.IncludeInPlan).Select(i => i.Id).ToHashSet(), debts, accounts,
            setAsideIds, reserveIds, obligations, PlannedMonthlyIncome(incomes),
            FundMoves.PoolAccountIds(funds, accounts, FundMoves.Planned(allIncomes)), funds);
    }

    /// <summary>The payday moves (and reserves) as planned, with what's needed to show them.</summary>
    private record MovePlan(List<PlannedMove> Moves, Func<int, DateOnly, int, bool> Handled, Dictionary<int, decimal> ReserveOpening,
        Dictionary<int, List<CashFlowTransaction>> ReleaseRows);

    private async Task<MovePlan> PlanAllMovesAsync(int userId, DateOnly today, PlanInputs inputs)
    {
        var to = await MovesHorizonAsync(userId, today);
        var (cash, handled, releaseRows) = await LoadMoveInputsAsync(userId, inputs, today, to);
        var opening = new Dictionary<int, decimal>();
        var moves = PlanMoves(inputs.Incomes, inputs.Obligations, inputs.Planned, today, to, cash, handled, opening);
        return new MovePlan(moves, handled, opening, releaseRows);
    }

    public async Task<AccountReserve?> GetReserveAsync(int userId, int accountId, DateOnly today)
    {
        var inputs = await PrepareAsync(userId, today);
        if (!inputs.ReserveIds.Contains(accountId)) return null;
        var plan = await PlanAllMovesAsync(userId, today, inputs);
        return ReserveFor(accountId, plan, inputs.Obligations);
    }

    private static AccountReserve ReserveFor(int accountId, MovePlan plan, IReadOnlyList<Obligation> obligations) =>
        new(accountId, plan.ReserveOpening.GetValueOrDefault(accountId),
            plan.Moves.Where(m => m.AccountId == accountId && m.Amount > 0)
                .Select(m => new ReserveEntry(m.Date, m.IsReserve ? $"Reserved for big bills: {m.IncomeName}" : $"Reserved for big bills: from {m.IncomeName}", m.Amount))
                .ToList(),
            ReleaseKeys(obligations, accountId));

    /// <summary>The cash-flow entries (category, reference) that pay the obligations planned into an account.</summary>
    public static HashSet<(TransactionCategory, int)> ReleaseKeys(IEnumerable<Obligation> obligations, int accountId) =>
        obligations.Where(o => o.MoveToAccountId == accountId).Select(o => (o.Kind switch
        {
            ObligationKind.Debt        => TransactionCategory.DebtPayment,
            ObligationKind.CardPayoff  => TransactionCategory.CardCharge,
            ObligationKind.SinkingFund => TransactionCategory.SinkingFundPayment,
            _                          => TransactionCategory.Bill
        }, o.SourceId)).ToHashSet();

    public async Task<PaycheckPlan> GetAsync(int userId, DateOnly today)
    {
        var inputs = await PrepareAsync(userId, today);
        var (incomes, excludedIncomeIds, debts, accounts, setAsideIds, reserveIds, obligations, planned, _, _) = inputs;
        // One-off checks still to come (a bonus, a reimbursement) get their own cards, carrying no bills, so the user can
        // decide now what each is for; nothing else counts on them. Once cleared, they're part of the balance.
        var oneOffs = (await cfRepo.GetProjectedForCategoryAsync(userId, TransactionCategory.Income))
            .Where(t => t.IsOneOffCheck && t.TransactionDate >= today.AddDays(-31) && t.TransactionDate <= today.AddDays(HorizonDays));
        var paychecks = Paychecks(incomes, today, today.AddDays(HorizonDays)).Concat(oneOffs.Select(OneOffPaycheck))
            .OrderBy(p => p.Date).ThenBy(p => p.IncomeName).ToList();
        var allocations = Allocate(paychecks, obligations, planned, IncomeBasisFor(incomes));
        var moveIds = inputs.MoveIds;

        // The payday moves and reserves exactly as cash flow has them, catch-up included.
        MovePlan? movePlan = null;
        if (moveIds.Count > 0)
        {
            movePlan = await PlanAllMovesAsync(userId, today, inputs);
            var (moves, handled) = (movePlan.Moves, movePlan.Handled);
            allocations = allocations.Select(a =>
            {
                if (a.Paycheck.IncomeId == 0 || moveIds.Any(id => handled(a.Paycheck.IncomeId, a.Paycheck.Date, id))) return a;
                var mine = moves.Where(m => m.IncomeId == a.Paycheck.IncomeId && m.Date == a.Paycheck.Date).ToList();
                return a with
                {
                    PlannedMoves = mine.Where(m => m.Amount > 0).Select(m => (m.AccountId, m.Amount)).ToList(),
                    MoveShortfalls = mine.Where(m => m.Uncovered > 0)
                        .Select(m => new MoveShortfall(m.AccountId, m.Uncovered, m.UncoveredDate!.Value)).ToList()
                };
            }).ToList();
        }

        // The checks the plan counts on: an expected one-time income isn't one of them.
        var counted = paychecks.Where(p => !p.IsOneTime).ToList();
        var nextPayday = counted.Where(p => p.Date >= today).Select(p => (DateOnly?)p.Date).FirstOrDefault();
        // Today through the day before the paycheck after next: what today's money has to carry.
        var through = WindowEnd(counted, today, today);

        // Reserve-here accounts: what's reserved isn't available. Their reserve (today's, and each payday's) is taken
        // out of the spending timeline, and paying a reserved bill gives it back — the bill itself is already there.
        var reserves = reserveIds.Where(_ => movePlan is not null)
            .Select(id => ReserveFor(id, movePlan!, obligations)).ToList();
        var notAvailable = new List<CashLine>();
        // "Keep at least" minimums of the spending accounts aren't available either.
        var minimumsKept = accounts.Where(a => !setAsideIds.Contains(a.Id) && a.AccountType is AccountType.Checking or AccountType.Savings)
            .Sum(a => a.KeepAtLeast);
        if (minimumsKept > 0)
            notAvailable.Add(new CashLine(today, "", "Kept as account minimums", -minimumsKept, TransactionCategory.Other));
        foreach (var r in reserves)
        {
            var name = accounts.First(a => a.Id == r.AccountId).Name;
            notAvailable.Add(new CashLine(today, name, "Reserved for big bills", -r.Opening, TransactionCategory.Other));
            notAvailable.AddRange(r.Added.Select(e => new CashLine(e.Date, name, e.Description, -e.Amount, TransactionCategory.Other)));
            notAvailable.AddRange(movePlan!.ReleaseRows.GetValueOrDefault(r.AccountId, [])
                .Select(t => new CashLine(t.TransactionDate, name, "Released: " + t.Description, -t.Amount, TransactionCategory.Other)));
        }

        // Spending money: checking/savings except set-aside accounts. Their money is spoken for, and the payday
        // transfers into them show up here as money going out.
        var cash = await LoadCashAsync(userId, accounts.Where(a => !setAsideIds.Contains(a.Id)), today, today.AddDays(HorizonDays),
            excludedIncomeIds, notAvailable);
        var setAsideStatus = new List<SetAsideAccountStatus>();
        foreach (var account in accounts.Where(a => setAsideIds.Contains(a.Id)))
        {
            var own = await LoadCashAsync(userId, [account], today, today.AddDays(HorizonDays), excludedIncomeIds);
            var (lowDate, low) = own.Timeline.Lowest(today, today.AddDays(HorizonDays));
            low -= account.KeepAtLeast;   // short means below its minimum
            setAsideStatus.Add(new SetAsideAccountStatus(account.Id, account.Name, account.CurrentBalance, lowDate, low,
                own.Lines.Where(l => l.Amount < 0 && l.Date <= today.AddMonths(1)).OrderBy(l => l.Date).ThenBy(l => l.Description).ToList()));
        }
        foreach (var r in reserves)
        {
            // The reserve itself: today's amount, plus each payday's, minus each reserved bill as it's paid.
            var name = accounts.First(a => a.Id == r.AccountId).Name;
            var released = movePlan!.ReleaseRows.GetValueOrDefault(r.AccountId, [])
                .Select(t => new CashLine(t.TransactionDate, name, t.Description, t.Amount, t.Category)).ToList();
            var envelope = CashTimeline.Build(r.Opening,
                r.Added.Select(e => new CashLine(e.Date, name, e.Description, e.Amount, TransactionCategory.Other)).Concat(released),
                today, today.AddDays(HorizonDays));
            var (lowDate, low) = envelope.Lowest(today, today.AddDays(HorizonDays));
            setAsideStatus.Add(new SetAsideAccountStatus(r.AccountId, name, r.Opening, lowDate, low,
                released.Where(l => l.Date <= today.AddMonths(1)).OrderBy(l => l.Date).ThenBy(l => l.Description).ToList(), IsReserve: true));
        }
        decimal? safeNow = null;
        if (cash.HasAccounts)
        {
            safeNow = cash.Timeline.Lowest(today, through).Balance;
            var opening = accounts.Where(a => !setAsideIds.Contains(a.Id) && a.AccountType is AccountType.Checking or AccountType.Savings)
                .Sum(a => a.CurrentBalance) - minimumsKept - reserves.Sum(r => r.Opening);
            allocations = ApplyBroughtOver(allocations,
                BroughtOverPool(cash.Timeline, opening, cash.Lines, today, counted.Select(p => (DateOnly?)p.Date).FirstOrDefault()));
            allocations = ApplyCashLimits(allocations, counted, cash.Timeline, today);
            allocations = SuggestMoves(allocations, counted, cash.Lines, today);
        }

        // A fund's money moving from savings to the account that pays it isn't money going out.
        var fundPayMoves = cash.Lines.Where(l => l.Category == TransactionCategory.SinkingFundPayment && l.Amount > 0)
            .Select(l => (l.Date, l.Amount)).ToHashSet();

        return new PaycheckPlan
        {
            Today = today,
            PlannedMonthlyIncome = planned,
            Obligations = obligations.OrderByDescending(o => o.Monthly).ToList(),
            Paychecks = allocations,
            ExtraPrincipalTarget = debts
                .Where(d => d.Balance > 0 && d.AcceptsExtraPrincipal)
                .OrderByDescending(d => d.EffectiveInterestRate(today)).ThenByDescending(d => d.InterestRate).ThenBy(d => d.Balance)
                .FirstOrDefault(),
            NextPayday = nextPayday,
            SafeToSpendNow = safeNow,
            SafeToSpendThrough = cash.HasAccounts ? through : null,
            MinimumsKept = minimumsKept,
            HasMortgage = debts.Any(d => d.DebtType == DebtType.Mortgage && d.Balance > 0),
            SetAsideAccounts = setAsideStatus,
            AccountNames = accounts.ToDictionary(a => a.Id, a => a.Name),
            StillToComeOut = cash.Lines
                .Where(l => l.Amount < 0 && l.Date <= through && l.Category != TransactionCategory.SinkingFundContribution
                            && !(l.Category == TransactionCategory.SinkingFundPayment && fundPayMoves.Contains((l.Date, -l.Amount))))
                .OrderBy(l => l.Date).ThenBy(l => l.Description).ToList(),
            PendingFromBeforeToday = cash.Lines.Where(l => l.Date < today).OrderBy(l => l.Date).ToList()
        };
    }

    public async Task<PlanTimeline> GetTimelineAsync(int userId, PaycheckPlan plan)
    {
        var today = plan.Today;
        var to = today.AddDays(HorizonDays);
        var accounts = (await accountRepo.GetAllAsync(userId))
            .Where(a => a.AccountType is AccountType.Checking or AccountType.Savings).ToList();
        var setAsideIds = SetAsideAccountIds(accounts);
        // Same entries the plan counts on: no excluded incomes, no one-off checks until they're cleared.
        var excluded = (await incomeRepo.GetAllAsync(userId, activeOnly: true)).Where(i => !i.IncludeInPlan).Select(i => i.Id).ToHashSet();
        var pending = new List<CashFlowTransaction>();
        foreach (var a in accounts)
            pending.AddRange((await cfRepo.GetForAccountAsync(a.Id, userId, today.AddYears(-5), to))
                .Where(t => !(t.Category == TransactionCategory.Income && t.ReferenceId is { } iid && excluded.Contains(iid)))
                .Where(t => !t.IsOneOffCheck));
        // Sinking funds are envelopes too: contributions and payday moves due before a fund's date count, even beyond the timeline.
        var funds = (await fundRepo.GetAllAsync(userId, activeOnly: true)).ToList();
        var allIncomes = await incomeRepo.GetAllAsync(userId, activeOnly: true);
        var poolIds = FundMoves.PoolAccountIds(funds, accounts, FundMoves.Planned(allIncomes));
        var inFunds = funds.Where(f => f.BankAccountId is { } id && poolIds.Contains(id) && !f.SaveInSetAsideAccount)
            .GroupBy(f => f.BankAccountId!.Value).ToDictionary(g => g.Key, g => g.Sum(f => f.CurrentSaved));
        var timelineAccounts = accounts
            .Select(a => new TimelineAccount(a.Id, a.Name,
                setAsideIds.Contains(a.Id) ? TimelineRole.SetAside : a.AccountType == AccountType.Savings ? TimelineRole.Savings : TimelineRole.Spending,
                a.CurrentBalance, a.KeepAtLeast, inFunds.GetValueOrDefault(a.Id)))
            .OrderBy(a => a.Role).ThenBy(a => a.Name)
            .ToList();
        var coming = funds.Count == 0 ? [] : (await cfRepo.GetProjectedForCategoryAsync(userId, TransactionCategory.SinkingFundContribution))
            .Concat(await cfRepo.GetProjectedForCategoryAsync(userId, TransactionCategory.SetAsideTransfer)).ToList();
        var fundBills = funds.Count == 0 ? [] : (await billRepo.GetOccurrencesForSinkingFundAsync(userId)).ToList();
        return PlanTimeline.Build(today, to, timelineAccounts, pending, plan, PlanTimeline.FundsAsEnvelopes(funds, coming, poolIds, fundBills));
    }

    public async Task AddMoveAsync(int userId, SuggestedMove move, DateOnly date)
    {
        if (move.Amount <= 0 || move.FromAccountId == move.ToAccountId) return;
        var accounts = (await accountRepo.GetAllAsync(userId)).ToDictionary(a => a.Id);
        if (!accounts.TryGetValue(move.FromAccountId, out var from) || !accounts.TryGetValue(move.ToAccountId, out var to)) return;
        await cfRepo.InsertManualAsync(new CashFlowTransaction
        {
            UserId = userId, BankAccountId = from.Id, TransactionDate = date, Amount = -move.Amount,
            Description = $"Move to {to.Name}", Category = TransactionCategory.Other, IsProjected = true
        });
        await cfRepo.InsertManualAsync(new CashFlowTransaction
        {
            UserId = userId, BankAccountId = to.Id, TransactionDate = date, Amount = move.Amount,
            Description = $"Moved from {from.Name}", Category = TransactionCategory.Other, IsProjected = true
        });
    }

    public static HashSet<int> SetAsideAccountIds(IEnumerable<BankAccount> accounts) =>
        accounts.Where(a => a.IsSetAsideAccount && a.AccountType is AccountType.Checking or AccountType.Savings).Select(a => a.Id).ToHashSet();

    /// <summary>Accounts marked "Reserve big bills here" (a set-aside account already keeps all of it aside).</summary>
    public static HashSet<int> ReserveAccountIds(IEnumerable<BankAccount> accounts) =>
        accounts.Where(a => a.ReserveBigBillsHere && !a.IsSetAsideAccount && a.AccountType is AccountType.Checking or AccountType.Savings)
            .Select(a => a.Id).ToHashSet();

    public List<Obligation> BuildObligations(
        DateOnly today, IEnumerable<Bill> bills, IReadOnlyList<Debt> debts, IEnumerable<DebtGroup> groups, IEnumerable<SinkingFund> funds,
        IReadOnlySet<int>? setAsideAccountIds = null, IEnumerable<PaidFromIncome>? paidFrom = null, IEnumerable<Income>? incomes = null,
        IEnumerable<BankAccount>? accounts = null)
    {
        var incomeById = (incomes ?? []).ToDictionary(i => i.Id);
        // Incomes chosen to pay each item; none means every paycheck.
        var chosen = (paidFrom ?? []).GroupBy(p => (p.ItemType, p.ItemId))
            .ToDictionary(g => g.Key, g => (IReadOnlyCollection<int>)g.Select(p => p.IncomeId).ToList());
        IReadOnlyCollection<int>? PaidBy(PlanItemType type, int id) => chosen.GetValueOrDefault((type, id));

        var result = new List<Obligation>();
        var debtById = debts.ToDictionary(d => d.Id);
        var groupList = groups.ToList();
        var groupAccount = groupList.ToDictionary(g => g.Id, g => g.BankAccountId);
        // A debt is paid from its own account, or its group's (as debt projections do).
        int? DebtAccount(Debt d) => d.BankAccountId ?? (d.GroupId is { } gid ? groupAccount.GetValueOrDefault(gid) : null);
        int? MoveTo(int? accountId) => accountId is { } a && setAsideAccountIds?.Contains(a) == true ? a : null;

        foreach (var bill in bills.Where(b => b.Amount > 0))
        {
            if (bill.DebtId is { } cardId)
            {
                // Charged to a card: paid from the bank on the card's due date when the card pays off its charges.
                // Charges carried on the card are covered by the card's own payment instead.
                if (debtById.TryGetValue(cardId, out var card) && card.PayOffChargesMonthly)
                    result.Add(new Obligation(ObligationKind.CardPayoff, bill.Id, $"{bill.Name} (via {card.Name})", bill.MonthlyEquivalent,
                        PlanAction.SetAside, card.CardPaymentDateFor(bill.UpcomingDueDate(today)), MoveTo(DebtAccount(card)), PaidBy(PlanItemType.Bill, bill.Id)));
                continue;
            }
            result.Add(new Obligation(ObligationKind.Bill, bill.Id, bill.Name, bill.MonthlyEquivalent,
                bill.PaymentFlexibility == PaymentFlexibility.PartsEarly ? PlanAction.PayNow : PlanAction.SetAside,
                bill.UpcomingDueDate(today), MoveTo(bill.BankAccountId), PaidBy(PlanItemType.Bill, bill.Id)));
        }

        // Debts: a group's strategy decides each debt's payment; ungrouped debts pay their minimum. Fees saved for by a
        // sinking fund are left out here — the fund's contribution is counted instead.
        var payments = new Dictionary<int, decimal>();
        foreach (var group in groupList)
        {
            var groupDebts = debts.Where(d => d.GroupId == group.Id).ToList();
            if (groupDebts.Count == 0) continue;
            var plan = payoff.Calculate(groupDebts, group.MonthlyBudget).ForStrategy(group.Strategy);
            foreach (var d in groupDebts)
                payments[d.Id] = plan.NextPaymentAmounts.GetValueOrDefault(d.Id, d.MinimumPayment);
        }
        foreach (var debt in debts.Where(d => d.Balance > 0))
        {
            // Paid per paycheck: a fixed payment on each of one income's paychecks, straight from it.
            if (debt.PaysPerPaycheck && incomeById.TryGetValue(debt.PerPaycheckIncomeId!.Value, out var payer))
            {
                var each = debt.PerPaycheckAmount!.Value;
                result.Add(new Obligation(ObligationKind.Debt, debt.Id, debt.Name, each * PlannedPaychecksPerMonth(payer.Frequency),
                    PlanAction.PayNow, debt.NextPaymentDate, null, [payer.Id], each));
                continue;
            }
            var monthly = payments.GetValueOrDefault(debt.Id, debt.MinimumPayment)
                          + debt.Fees.Where(f => f.IsActive && f.SinkingFundId is null).Sum(f => f.MonthlyEquivalent);
            if (monthly <= 0) continue;
            result.Add(new Obligation(ObligationKind.Debt, debt.Id, debt.Name, Math.Round(monthly, 2),
                debt.PaymentFlexibility == PaymentFlexibility.PartsEarly ? PlanAction.PayNow : PlanAction.SetAside,
                debt.NextPaymentDate, MoveTo(DebtAccount(debt)), PaidBy(PlanItemType.Debt, debt.Id)));
        }

        // A sinking fund's contribution moves once a month in full, so like any full-amount item each paycheck sets
        // its share aside. Only items marked "can pay in parts, early" are paid a share now. One saved in a set-aside
        // account is moved there on payday instead.
        // One kept in an account no check lands in (savings) is an envelope there: each check moves its share on
        // payday, at the fund's normal pace (its target over its period, or the contribution set); catching up on a
        // skipped move, or on a fund started late, is the payday moves' catch-up, against when the money leaves.
        var planned = FundMoves.Planned(incomes ?? []);
        var accountById = (accounts ?? []).ToDictionary(a => a.Id);
        foreach (var fund in funds)
        {
            if (fund.BankAccountId is { } keptId && FundMoves.FilledByPaydayMoves(fund, accountById.GetValueOrDefault(keptId), planned))
            {
                var pace = Math.Min(fund.MonthlyContribution ?? Math.Ceiling(fund.TargetAmount / fund.PeriodMonths * 100) / 100, fund.AmountNeeded);
                if (pace > 0)
                    result.Add(new Obligation(ObligationKind.SinkingFund, fund.Id, fund.Name, Math.Round(pace, 2),
                        PlanAction.SetAside, fund.NextDueDate, keptId, PaidBy(PlanItemType.SinkingFund, fund.Id)));
                continue;
            }
            if (fund.EffectiveMonthlyContribution <= 0) continue;
            result.Add(new Obligation(ObligationKind.SinkingFund, fund.Id, fund.Name, Math.Round(fund.EffectiveMonthlyContribution, 2),
                PlanAction.SetAside, fund.NextDueDate, fund.SaveInSetAsideAccount ? MoveTo(fund.BankAccountId) : null, PaidBy(PlanItemType.SinkingFund, fund.Id)));
        }

        // Spending envelopes: each checking account's monthly spending money, filled by each check's share. It stays in
        // the account (nothing is paid or moved), so the checks only have what's left beyond it as overage.
        foreach (var account in (accounts ?? []).Where(a => a.SpendingBudget is > 0 && a.AccountType == AccountType.Checking
                                                            && setAsideAccountIds?.Contains(a.Id) != true))
            result.Add(new Obligation(ObligationKind.Spending, account.Id, $"Spending money ({account.Name})", account.SpendingBudget!.Value,
                PlanAction.PayNow, null, null, PaidBy(PlanItemType.SpendingBudget, account.Id)));

        return result;
    }

    /// <summary>The day before the paycheck after the next one following <paramref name="payday"/> — the window a
    /// paycheck has to carry bills through (about a month out when fewer paychecks are known).</summary>
    public static DateOnly WindowEnd(IReadOnlyList<Paycheck> paychecks, DateOnly payday, DateOnly today)
    {
        var next = paychecks.Where(p => p.Date > payday).Select(p => (DateOnly?)p.Date).FirstOrDefault();
        var afterNext = next is { } n ? paychecks.Where(p => p.Date > n).Select(p => (DateOnly?)p.Date).FirstOrDefault() : null;
        var end = (afterNext ?? (payday < today ? today : payday).AddMonths(1)).AddDays(-1);
        return end < today ? today : end;
    }

    /// <summary>Paychecks the plan counts on per month: weekly 4, bi-weekly 2, semi-monthly 2, monthly 1, yearly none
    /// (a yearly check is extra).</summary>
    public static int PlannedPaychecksPerMonth(IncomeFrequency f) => f switch
    {
        IncomeFrequency.Weekly      => 4,
        IncomeFrequency.BiWeekly    => 2,
        IncomeFrequency.SemiMonthly => 2,
        IncomeFrequency.Yearly      => 0,
        _                           => 1
    };

    public static decimal PlannedMonthlyIncome(IEnumerable<Income> incomes) =>
        incomes.Sum(i => i.EstimatedAmount * PlannedPaychecksPerMonth(i.Frequency));

    /// <summary>A weekly or bi-weekly paycheck beyond the month's regular count — the 5th Friday, the 3rd bi-weekly
    /// payday — or any yearly one, like a bonus.</summary>
    public static bool IsExtraPaycheck(IncomeFrequency f, DateOnly date) => f switch
    {
        IncomeFrequency.Weekly   => (date.Day - 1) / 7 + 1 > 4,
        IncomeFrequency.BiWeekly => (date.Day - 1) / 14 + 1 > 2,
        IncomeFrequency.Yearly   => true,
        _                        => false
    };

    /// <summary>Expected paychecks from each source's next pay date (even if it's a little overdue) through <paramref name="to"/>.</summary>
    public static List<Paycheck> Paychecks(IEnumerable<Income> incomes, DateOnly today, DateOnly to)
    {
        var result = new List<Paycheck>();
        foreach (var income in incomes.Where(i => i.EstimatedAmount > 0))
        {
            var probe = new Income { NextPaymentDate = income.NextPaymentDate, Frequency = income.Frequency };
            for (var guard = 0; probe.NextPaymentDate <= to && guard < 400; guard++)
            {
                if (probe.NextPaymentDate >= today.AddDays(-31))
                {
                    var extra = IsExtraPaycheck(income.Frequency, probe.NextPaymentDate);
                    result.Add(new Paycheck(probe.NextPaymentDate, income.Name, income.EstimatedAmount,
                        extra, income.Id, income.BankAccountId, extra && income.ExtraChecksShareBills));
                }
                probe.NextPaymentDate = probe.AdvancePaymentDate();
            }
        }
        return result.OrderBy(p => p.Date).ThenBy(p => p.IncomeName).ToList();
    }

    /// <summary>A pending one-off check as a card: free (no bills) and not counted on. Income id 0, so an amount paid
    /// "per check" from its income source isn't taken from it.</summary>
    public static Paycheck OneOffPaycheck(CashFlowTransaction t) =>
        new(t.TransactionDate, t.Description, t.Amount, IsExtra: true, IncomeId: 0, t.BankAccountId, ExtraSharesBills: false, IsOneTime: true);

    /// <summary>What each paycheck's share is measured against, for the included incomes.</summary>
    public static IncomeBasis IncomeBasisFor(IEnumerable<Income> incomes) => new(incomes);

    /// <summary>
    /// The part of an obligation's monthly amount a paycheck carries: its size ÷ what the incomes in the plan pay that
    /// month in checks that carry bills, or — for an obligation paid from chosen incomes — its size ÷ what those
    /// incomes pay that month, and nothing from other incomes. Most months that's the planned monthly income; a month
    /// with an extra check that shares the bills spreads them over all its checks. Extra checks kept free carry
    /// nothing. Chosen incomes that aren't in the plan (inactive, left out, deleted), or that have no regular checks,
    /// don't count; if none are left, every paycheck carries it. Without a basis (paychecks built by hand), the share
    /// is the paycheck ÷ planned monthly income.
    /// </summary>
    public static decimal ShareFor(Obligation o, Paycheck p, decimal plannedMonthlyIncome, IncomeBasis? basis)
    {
        if (p.IsFree) return 0;
        if (basis is null) return plannedMonthlyIncome > 0 ? p.Amount / plannedMonthlyIncome : 0;
        if (o.PaidFromIncomeIds is { Count: > 0 } ids && basis.Planned(ids) > 0)
            return ids.Contains(p.IncomeId) ? Part(p.Amount, basis.MonthTotal(p.Date, ids), basis.Planned(ids)) : 0;
        return Part(p.Amount, basis.MonthTotal(p.Date), plannedMonthlyIncome);
    }

    /// <summary>The paycheck's part of the month's total (the planned amount if the month's comes to nothing).</summary>
    private static decimal Part(decimal amount, decimal monthTotal, decimal planned) =>
        monthTotal >= amount && monthTotal > 0 ? amount / monthTotal : planned > 0 ? amount / planned : 0;

    public static List<PaycheckAllocation> Allocate(IEnumerable<Paycheck> paychecks, IReadOnlyList<Obligation> obligations, decimal plannedMonthlyIncome,
        IncomeBasis? basis = null) =>
        paychecks.Select(p =>
        {
            var everyCheck = new Obligation(ObligationKind.Bill, 0, "", 0, PlanAction.PayNow, null);
            var share = plannedMonthlyIncome <= 0 ? 0m : ShareFor(everyCheck, p, plannedMonthlyIncome, basis);
            List<PlanLine> lines = obligations
                .Select(o => new PlanLine(o, o.PerPaycheck is { } fixedAmount
                    ? (o.PaidFromIncomeIds?.Contains(p.IncomeId) == true ? fixedAmount : 0)
                    : Math.Round(o.Monthly * ShareFor(o, p, plannedMonthlyIncome, basis), 2)))
                .Where(l => l.Amount > 0)
                .OrderBy(l => l.Obligation.Action).ThenBy(l => l.Obligation.NextDue ?? DateOnly.MaxValue).ThenBy(l => l.Obligation.Name)
                .ToList();
            return new PaycheckAllocation(p, share, lines);
        }).ToList();

    public async Task PushSetAsideTransfersAsync(int userId)
    {
        var today = DateOnly.FromDateTime(DateTime.Today);
        await cfRepo.DeleteProjectedForCategoryAsync(userId, TransactionCategory.SetAsideTransfer);
        var inputs = await PrepareAsync(userId, today);
        // Reserve-here accounts need transfers too, from paychecks that land in another account.
        if (inputs.MoveIds.Count == 0) return;

        var to = await MovesHorizonAsync(userId, today);
        var (cash, handled, _) = await LoadMoveInputsAsync(userId, inputs, today, to);
        var rows = SetAsideTransfers(userId, inputs.Incomes, inputs.Obligations, inputs.Planned,
            inputs.Accounts.ToDictionary(a => a.Id, a => a.Name), today, to, cash, handled);
        if (rows.Count > 0) await cfRepo.BulkInsertProjectedAsync(rows);
    }

    /// <summary>How far ahead payday transfers are planned: the user's cash-flow horizon.</summary>
    private async Task<DateOnly> MovesHorizonAsync(int userId, DateOnly today) =>
        today.AddMonths(Math.Clamp((await userRepo.GetByIdAsync(userId))?.CashFlowHorizonMonths ?? 12, 1, 60));

    public static string MoveOutDescription(string incomeName, string toAccount) => $"{TransferOutPrefix}{incomeName} to {toAccount}";

    /// <summary>
    /// The days a set-aside transfer can be dated: from its payday through the day before the income's next payday, so
    /// it still stands for that payday's move. For a payday before the income's next one (that check is already
    /// cleared), any day before the next payday. <paramref name="transferDate"/> is the transfer's current date.
    /// </summary>
    public static (DateOnly From, DateOnly Through) TransferDays(Income income, DateOnly transferDate)
    {
        if (transferDate < income.NextPaymentDate) return (DateOnly.MinValue, income.NextPaymentDate.AddDays(-1));
        var probe = new Income { NextPaymentDate = income.NextPaymentDate, Frequency = income.Frequency };
        for (var guard = 0; guard < 2000; guard++)
        {
            var payday = probe.NextPaymentDate;
            var next = probe.AdvancePaymentDate();
            if (next > transferDate) return (payday, next.AddDays(-1));
            probe.NextPaymentDate = next;
        }
        return (transferDate, transferDate);
    }

    /// <summary>The other side of a set-aside transfer (out of one account, into the other): same income, same date,
    /// opposite amount. The two sides are always changed together, so they stay matched.</summary>
    public static CashFlowTransaction? TransferPair(IEnumerable<CashFlowTransaction> incomeTransfers, CashFlowTransaction t) =>
        incomeTransfers.FirstOrDefault(p => p.Id != t.Id && p.Category == TransactionCategory.SetAsideTransfer
                                            && p.TransactionDate == t.TransactionDate && p.Amount == -t.Amount);
    public static string MoveInDescription(string incomeName) => $"{TransferOutPrefix}from {incomeName}";

    /// <summary>
    /// What planning the payday moves needs from cash flow: each set-aside account's balance and pending entries
    /// (generated transfers left out: they're what's being planned, while ones the user edited or submitted stay), and
    /// which paychecks' moves the user already kept, cleared or skipped — those aren't planned again.
    /// </summary>
    private async Task<(Dictionary<int, SetAsideCash> Cash, Func<int, DateOnly, int, bool> Handled, Dictionary<int, List<CashFlowTransaction>> ReleaseRows)>
        LoadMoveInputsAsync(int userId, PlanInputs inputs, DateOnly today, DateOnly to)
    {
        var (incomes, accounts, setAsideIds) = (inputs.Incomes, inputs.Accounts, inputs.SetAsideIds);
        var cash = new Dictionary<int, SetAsideCash>();
        var releaseRows = new Dictionary<int, List<CashFlowTransaction>>();
        foreach (var a in accounts.Where(a => inputs.MoveIds.Contains(a.Id)))
        {
            var rows = await cfRepo.GetForAccountAsync(a.Id, userId, today.AddYears(-5), to);
            if (inputs.FundPoolIds.Contains(a.Id))
            {
                // Only the funds' envelopes count, not the account's other money: what they've saved, less what they pay
                // (or move to the account they're paid from) as it goes, plus transfers the user kept.
                var poolFunds = inputs.Funds.Where(f => f.BankAccountId == a.Id && !f.SaveInSetAsideAccount).ToList();
                var fundIds = poolFunds.Select(f => f.Id).ToHashSet();
                cash[a.Id] = new SetAsideCash(poolFunds.Sum(f => f.CurrentSaved), rows
                    .Where(t => (t.Category == TransactionCategory.SinkingFundPayment && t.ReferenceId is { } r && fundIds.Contains(r))
                                || (t.Category == TransactionCategory.SetAsideTransfer && (t.IsManualOverride || t.IsSubmitted)))
                    .Select(t => (t.TransactionDate, t.Amount)).ToList());
                continue;
            }
            if (inputs.ReserveIds.Contains(a.Id))
            {
                // Only the reserved bills come out of the reserve; the account's other money is the user's to spend.
                var keys = ReleaseKeys(inputs.Obligations, a.Id);
                var released = rows.Where(t => t.Amount < 0 && !t.IsExtraPayment && t.ReferenceId is { } r && keys.Contains((t.Category, r))).ToList();
                releaseRows[a.Id] = released;
                // The minimum isn't part of what can be reserved.
                cash[a.Id] = new SetAsideCash(a.CurrentBalance - a.KeepAtLeast, released.Select(t => (t.TransactionDate, t.Amount)).ToList(), IsReserve: true);
                continue;
            }
            // Catch-up keeps a set-aside account above its minimum, not just above zero.
            cash[a.Id] = new SetAsideCash(a.CurrentBalance - a.KeepAtLeast, rows
                .Where(t => t.Category != TransactionCategory.SetAsideTransfer || t.IsManualOverride || t.IsSubmitted)
                .Select(t => (t.TransactionDate, t.Amount)).ToList());
        }

        // A transfer the user kept (edited, submitted) or cleared/skipped stands for its payday's move, even when it was
        // moved to a later day in that pay period (see TransferDays).
        var kept = (await cfRepo.GetProjectedForCategoryAsync(userId, TransactionCategory.SetAsideTransfer))
            .Where(t => t.IsManualOverride || t.IsSubmitted)
            .Select(t => (t.BankAccountId, t.Description, t.TransactionDate));
        var done = (await actionLogRepo.GetRecentAsync(userId, null))
            .Select(l => (l.BankAccountId, l.Description, l.TransactionDate));
        var handled = HandledMoves(incomes, accounts.ToDictionary(a => a.Id, a => a.Name), kept.Concat(done));
        return (cash, handled, releaseRows);
    }

    /// <summary>
    /// Which paydays' moves the user already handled (income id, payday, set-aside account): a transfer side they kept
    /// (edited, submitted) or cleared/skipped, dated from that payday up to the income's next one — a transfer moved to a
    /// later day in the pay period still stands for its payday.
    /// </summary>
    /// <param name="handledRows">Transfer sides the user handled: account, description, date.</param>
    public static Func<int, DateOnly, int, bool> HandledMoves(IEnumerable<Income> incomes, IReadOnlyDictionary<int, string> accountNames,
        IEnumerable<(int BankAccountId, string Description, DateOnly Date)> handledRows)
    {
        var seen = handledRows.ToLookup(k => (k.BankAccountId, k.Description), k => k.Date);
        bool Seen(int account, string description, DateOnly payday, DateOnly nextPayday) =>
            seen[(account, description)].Any(d => d >= payday && d < nextPayday);

        var incomeById = incomes.ToDictionary(i => i.Id);
        return (incomeId, payday, accountId) =>
        {
            if (!incomeById.TryGetValue(incomeId, out var income)) return false;
            var next = new Income { NextPaymentDate = payday, Frequency = income.Frequency }.AdvancePaymentDate();
            return Seen(accountId, MoveInDescription(income.Name), payday, next)
                   || income.BankAccountId is { } from
                      && Seen(from, MoveOutDescription(income.Name, accountNames.GetValueOrDefault(accountId, "set-aside account")), payday, next);
        };
    }

    /// <summary>The payday transfers to set-aside accounts as cash-flow entries: pairs, always out then in — out of
    /// the account the paycheck lands in, into the set-aside account. See <see cref="PlanMoves"/>.</summary>
    public static List<CashFlowTransaction> SetAsideTransfers(int userId, IEnumerable<Income> incomes, IReadOnlyList<Obligation> obligations,
        decimal plannedMonthlyIncome, IReadOnlyDictionary<int, string> accountNames, DateOnly today, DateOnly to,
        IReadOnlyDictionary<int, SetAsideCash>? cash = null, Func<int, DateOnly, int, bool>? handled = null)
    {
        var result = new List<CashFlowTransaction>();
        foreach (var m in PlanMoves(incomes, obligations, plannedMonthlyIncome, today, to, cash, handled).Where(m => m.Amount > 0 && !m.IsReserve))
        {
            result.Add(new CashFlowTransaction
            {
                UserId = userId, BankAccountId = m.FromAccountId, TransactionDate = m.Date,
                Description = MoveOutDescription(m.IncomeName, accountNames.GetValueOrDefault(m.AccountId, "set-aside account")),
                Amount = -m.Amount, Category = TransactionCategory.SetAsideTransfer, ReferenceId = m.IncomeId, IsProjected = true
            });
            result.Add(new CashFlowTransaction
            {
                UserId = userId, BankAccountId = m.AccountId, TransactionDate = m.Date,
                Description = MoveInDescription(m.IncomeName), Amount = m.Amount,
                Category = TransactionCategory.SetAsideTransfer, ReferenceId = m.IncomeId, IsProjected = true
            });
        }
        return result;
    }

    /// <summary>
    /// Plans the payday moves to set-aside accounts. Each paycheck that carries bills moves its share of the obligations paid from
    /// each set-aside account, rounded up to whole dollars (extra checks kept free carry no share; none when the paycheck
    /// already lands in that account).
    /// <para>Shares alone take a few paydays to build up, so with <paramref name="cash"/> given, the moves also catch
    /// up: when the account would run short on a day, the paychecks from now to that day add the shortfall to their
    /// moves, split evenly. With one paycheck before a bill, that paycheck moves all the bill still needs. A move never
    /// takes more than the whole paycheck; any shortfall left over shows on the plan as money to move now.</para>
    /// </summary>
    /// <param name="handled">Moves the user already kept, cleared or skipped (income id, payday, account): not planned.</param>
    /// <param name="reserveOpening">Filled in for reserve-here accounts: how much of today's balance is reserved.</param>
    /// <remarks>A reserve-here account (<see cref="SetAsideCash.IsReserve"/>) is planned the same way, except that
    /// paychecks landing in it reserve their share where it is (a move to itself), and the reserve starts from what
    /// today's balance must hold for bills the shares won't cover in time.</remarks>
    public static List<PlannedMove> PlanMoves(IEnumerable<Income> incomes, IReadOnlyList<Obligation> obligations,
        decimal plannedMonthlyIncome, DateOnly today, DateOnly to,
        IReadOnlyDictionary<int, SetAsideCash>? cash = null, Func<int, DateOnly, int, bool>? handled = null,
        IDictionary<int, decimal>? reserveOpening = null)
    {
        var result = new List<PlannedMove>();
        if (plannedMonthlyIncome <= 0) return result;
        var incomeList = incomes.ToList();
        var basis = IncomeBasisFor(incomeList);
        var paychecks = Paychecks(incomeList.Where(i => i.BankAccountId is not null), today, to).Where(p => !p.IsOneTime).ToList();

        foreach (var (accountId, items) in obligations.Where(o => o.MoveToAccountId is not null)
                     .GroupBy(o => o.MoveToAccountId!.Value).Select(g => (g.Key, g.ToList())))
        {
            SetAsideCash? c = null;
            cash?.TryGetValue(accountId, out c);
            var isReserve = c?.IsReserve == true;
            var movers = paychecks
                .Where(p => (p.BankAccountId != accountId || isReserve) && handled?.Invoke(p.IncomeId, p.Date, accountId) != true)
                .ToList();
            var shares = movers.Select(p => PaycheckAllocation.RoundUpMove(
                items.Sum(o => Math.Round(o.Monthly * ShareFor(o, p, plannedMonthlyIncome, basis), 2)))).ToArray();
            var amounts = (decimal[])shares.Clone();
            var uncovered = new (decimal Short, DateOnly Date)[movers.Count];
            if (c is not null)
            {
                if (isReserve)
                {
                    var opening = ReserveOpening(movers, shares, c, today, to);
                    if (reserveOpening is not null) reserveOpening[accountId] = opening;
                    c = c with { Balance = opening };
                }
                CatchUp(movers, amounts, c, today, to);
                FindUncovered(movers, amounts, uncovered, c, today, to);
            }

            for (var i = 0; i < movers.Count; i++)
                if (amounts[i] > 0 || uncovered[i].Short > 0)
                    result.Add(new PlannedMove(movers[i].IncomeId, movers[i].IncomeName, movers[i].BankAccountId!.Value,
                        movers[i].Date, accountId, amounts[i], amounts[i] - shares[i],
                        uncovered[i].Short, uncovered[i].Short > 0 ? uncovered[i].Date : null));
        }
        return result.OrderBy(m => m.Date).ThenBy(m => m.IncomeName).ThenBy(m => m.AccountId).ToList();
    }

    /// <summary>
    /// How much of a reserve-here account's balance is reserved today: the most the reserved bills will need beyond
    /// what the paychecks' shares bring in by then (so the reserve, starting there, never runs out), but no more than
    /// the balance. Whatever that leaves short is for catch-up.
    /// </summary>
    public static decimal ReserveOpening(IReadOnlyList<Paycheck> movers, decimal[] shares, SetAsideCash cash, DateOnly today, DateOnly to)
    {
        var days = to.DayNumber - today.DayNumber + 1;
        if (days <= 0) return 0;
        int Day(DateOnly d) => Math.Max(0, d.DayNumber - today.DayNumber);
        var change = new decimal[days];
        foreach (var (date, amount) in cash.Flows)
            if (Day(date) < days) change[Day(date)] += amount;
        for (var j = 0; j < movers.Count; j++)
            if (Day(movers[j].Date) < days) change[Day(movers[j].Date)] += shares[j];
        decimal running = 0, lowest = 0;
        foreach (var x in change) { running += x; lowest = Math.Min(lowest, running); }
        return Math.Min(Math.Max(0, cash.Balance), -lowest);
    }

    /// <summary>
    /// After catch-up, any day the account is still below zero is one the paychecks couldn't cover: each such
    /// shortfall is put on the last paycheck before it (the last chance to have fixed it), at its worst. Shortfalls
    /// before the first paycheck aren't any paycheck's: the plan asks to move money now for those.
    /// </summary>
    private static void FindUncovered(IReadOnlyList<Paycheck> movers, decimal[] amounts, (decimal Short, DateOnly Date)[] uncovered,
        SetAsideCash cash, DateOnly today, DateOnly to)
    {
        var days = to.DayNumber - today.DayNumber + 1;
        if (days <= 0 || movers.Count == 0) return;
        int Day(DateOnly d) => Math.Max(0, d.DayNumber - today.DayNumber);
        var change = new decimal[days];
        foreach (var (date, amount) in cash.Flows)
            if (Day(date) < days) change[Day(date)] += amount;
        for (var j = 0; j < movers.Count; j++)
            if (Day(movers[j].Date) < days) change[Day(movers[j].Date)] += amounts[j];

        var balance = cash.Balance;
        var last = -1;
        for (var d = 0; d < days; d++)
        {
            balance += change[d];
            while (last + 1 < movers.Count && Day(movers[last + 1].Date) <= d) last++;
            if (balance >= 0 || last < 0) continue;
            if (-balance > uncovered[last].Short)
                uncovered[last] = (-balance, today.AddDays(d));
        }
    }

    /// <summary>Raises the moves (in date order) so the account's projected balance never goes below zero where a
    /// paycheck could have prevented it: each paycheck takes the largest even split of a shortfall still ahead.</summary>
    private static void CatchUp(IReadOnlyList<Paycheck> movers, decimal[] amounts, SetAsideCash cash, DateOnly today, DateOnly to)
    {
        var days = to.DayNumber - today.DayNumber + 1;
        if (days <= 0) return;
        int Day(DateOnly d) => Math.Max(0, d.DayNumber - today.DayNumber);   // overdue counts as today
        var flows = new decimal[days];
        foreach (var (date, amount) in cash.Flows)
            if (Day(date) < days) flows[Day(date)] += amount;

        for (var i = 0; i < movers.Count; i++)
        {
            var moves = new decimal[days];
            for (var j = 0; j < movers.Count; j++)
                if (Day(movers[j].Date) < days) moves[Day(movers[j].Date)] += amounts[j];

            var from = Day(movers[i].Date);
            var balance = cash.Balance;
            var need = 0m;
            var helping = i;   // movers i.. dated on or before the day being checked
            for (var d = 0; d < days; d++)
            {
                balance += flows[d] + moves[d];
                if (d < from) continue;
                while (helping < movers.Count && Day(movers[helping].Date) <= d) helping++;
                if (balance < 0) need = Math.Max(need, -balance / (helping - i));
            }
            if (need <= 0) continue;
            var cap = Math.Max(amounts[i], Math.Floor(movers[i].Amount));
            amounts[i] = Math.Min(cap, PaycheckAllocation.RoundUpMove(amounts[i] + need));
        }
    }

    /// <summary>
    /// Money already in the spending accounts that nothing due before the first payday needs: the lowest projected
    /// balance before it. When the first check is due today or overdue (not received yet, so not in the balance), it's
    /// the balance less minimums and reserves and less what's still pending from before today. Never below zero.
    /// </summary>
    /// <param name="opening">Today's spending-account balances less minimums kept and money reserved.</param>
    public static decimal BroughtOverPool(CashTimeline timeline, decimal opening, IEnumerable<CashLine> lines, DateOnly today, DateOnly? firstPayday)
    {
        if (firstPayday is not { } payday) return 0;
        var pool = payday > today
            ? timeline.Lowest(today, payday.AddDays(-1)).Balance
            : opening + lines.Where(l => l.Date < today && l.Category != TransactionCategory.Income).Sum(l => l.Amount);
        return Math.Max(0, pool);
    }

    /// <summary>
    /// Gives the money brought over to the checks, in date order: each check that can't carry its part alone gets
    /// what it's short, while the money lasts; whatever is left goes to the first check.
    /// </summary>
    public static List<PaycheckAllocation> ApplyBroughtOver(IEnumerable<PaycheckAllocation> allocations, decimal pool)
    {
        var result = allocations.OrderBy(a => a.Paycheck.Date).ThenBy(a => a.Paycheck.IncomeName).ToList();
        var first = result.FindIndex(a => !a.Paycheck.IsOneTime);   // an expected one-time income gets none of it
        if (pool <= 0 || first < 0) return result;
        for (var i = 0; i < result.Count && pool > 0; i++)
        {
            if (result[i].Paycheck.IsOneTime || result[i].SafeToSpend >= 0) continue;
            var take = Math.Min(pool, -result[i].SafeToSpend);
            result[i] = result[i] with { BroughtOver = result[i].BroughtOver + take };
            pool -= take;
        }
        if (pool > 0) result[first] = result[first] with { BroughtOver = result[first].BroughtOver + pool };
        return result;
    }

    /// <summary>
    /// For a check that's still short after the money brought over, or has to hold money back: the payments the user
    /// makes themselves from its payday through its low point (or, when short, until the next check comes in), which
    /// could move to a later date. Auto-drafts and payments already sent can't.
    /// </summary>
    public static List<PaycheckAllocation> SuggestMoves(IEnumerable<PaycheckAllocation> allocations, IReadOnlyList<Paycheck> paychecks,
        IEnumerable<CashLine> lines, DateOnly today)
    {
        var movable = lines.Where(l => l.Movable).ToList();
        return allocations.Select(a =>
        {
            if (a.Paycheck.IsOneTime || a.SafeToSpend >= 0 && a.HeldBack <= 0) return a;
            var from = a.Paycheck.Date < today ? today : a.Paycheck.Date;
            var next = paychecks.Where(p => p.Date > a.Paycheck.Date).Select(p => (DateOnly?)p.Date).FirstOrDefault();
            var to = a.SafeToSpend >= 0 && a.LowPointDate is { } low ? low
                : next is { } n ? n.AddDays(-1) : WindowEnd(paychecks, a.Paycheck.Date, today);
            var could = movable.Where(l => l.Date >= from && l.Date <= to).OrderBy(l => l.Date).ThenBy(l => l.Amount).ToList();
            return could.Count == 0 ? a : a with { CouldMove = could };
        }).ToList();
    }

    /// <summary>
    /// Caps each paycheck's safe-to-spend by cash flow, in date order, assuming every earlier paycheck's amount was
    /// spent on its payday. Each check covers its payday through the day before the paycheck after next, so together
    /// they cover every day: spending all the amounts shown never takes the balance below zero.
    /// </summary>
    public static List<PaycheckAllocation> ApplyCashLimits(
        IEnumerable<PaycheckAllocation> allocations, IReadOnlyList<Paycheck> paychecks, CashTimeline timeline, DateOnly today)
    {
        var result = new List<PaycheckAllocation>();
        var spent = 0m;
        foreach (var a in allocations.OrderBy(a => a.Paycheck.Date).ThenBy(a => a.Paycheck.IncomeName))
        {
            // An expected one-time income isn't in cash flow's counted money: it's checked against nothing, and
            // spending it is never assumed for the other checks.
            if (a.Paycheck.IsOneTime) { result.Add(a); continue; }
            var from = a.Paycheck.Date < today ? today : a.Paycheck.Date;
            var (date, low) = timeline.Lowest(from, WindowEnd(paychecks, a.Paycheck.Date, today));
            var checkedAllocation = a with { CashLimit = Math.Max(0, low - spent), LowPointDate = date, LowPointBalance = low - spent, EarlierSpending = spent };
            spent += Math.Max(0, checkedAllocation.Spendable);
            result.Add(checkedAllocation);
        }
        return result;
    }

    private record CashData(bool HasAccounts, CashTimeline Timeline, List<CashLine> Lines);

    /// <summary>The given accounts' checking/savings balances and their pending cash flow through <paramref name="to"/>
    /// — except income left out of the plan, which isn't counted on.</summary>
    /// <param name="notAvailable">Changes to what's available that aren't cash flow (reserves): in the timeline only.</param>
    private async Task<CashData> LoadCashAsync(int userId, IEnumerable<BankAccount> fromAccounts, DateOnly today, DateOnly to,
        HashSet<int> excludedIncomeIds, IEnumerable<CashLine>? notAvailable = null)
    {
        var accounts = fromAccounts.Where(a => a.AccountType is AccountType.Checking or AccountType.Savings).ToList();
        if (accounts.Count == 0) return new CashData(false, CashTimeline.Build(0, [], today, today), []);

        var lines = new List<CashLine>();
        foreach (var a in accounts)
            lines.AddRange((await cfRepo.GetForAccountAsync(a.Id, userId, today.AddYears(-5), to))
                .Where(t => !(t.Category == TransactionCategory.Income && t.ReferenceId is { } iid && excludedIncomeIds.Contains(iid)))
                .Where(t => !t.IsOneOffCheck)   // not counted on until it's cleared
                .Select(t => new CashLine(t.TransactionDate, a.Name, t.Description, t.Amount, t.Category, CashLine.IsMovable(t))));

        return new CashData(true, CashTimeline.Build(accounts.Sum(a => a.CurrentBalance), lines.Concat(notAvailable ?? []), today, to), lines);
    }
}

/// <summary>
/// Projected end-of-day checking/savings total for each day from today: current balances plus pending cash flow,
/// with entries dated before today applied today (they're still waiting to happen).
/// </summary>
public class CashTimeline
{
    private readonly SortedDictionary<DateOnly, decimal> _endOfDay = [];

    public static CashTimeline Build(decimal startingBalance, IEnumerable<CashLine> lines, DateOnly today, DateOnly to)
    {
        var timeline = new CashTimeline();
        var byDay = lines.GroupBy(l => l.Date < today ? today : l.Date).ToDictionary(g => g.Key, g => g.Sum(l => l.Amount));
        var running = startingBalance;
        for (var d = today; d <= to; d = d.AddDays(1))
        {
            running += byDay.GetValueOrDefault(d);
            timeline._endOfDay[d] = running;
        }
        return timeline;
    }

    /// <summary>The lowest end-of-day balance in [from, to], and the first day it happens.</summary>
    public (DateOnly Date, decimal Balance) Lowest(DateOnly from, DateOnly to)
    {
        var days = _endOfDay.Where(kv => kv.Key >= from && kv.Key <= to).ToList();
        if (days.Count == 0) return _endOfDay.Count == 0 ? (from, 0) : (_endOfDay.Last().Key, _endOfDay.Last().Value);
        var low = days.MinBy(kv => kv.Value);
        return (low.Key, low.Value);
    }
}
