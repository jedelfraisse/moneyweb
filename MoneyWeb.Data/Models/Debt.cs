namespace MoneyWeb.Data.Models;

public enum DebtPaymentMethod
{
    AutoDraft = 0,
    Manual = 1
}

/// <summary>How a bill or debt can be paid — used to decide whether a paycheck pays a share of it or sets a share aside.</summary>
public enum PaymentFlexibility
{
    /// <summary>One payment for the full amount on the due date (most utilities, subscriptions, insurance).</summary>
    FullOnDueDate = 0,

    /// <summary>Accepts partial payments before the due date (many mortgages, some rent and utilities).</summary>
    PartsEarly = 1
}

/// <summary>The kinds of extra payment (on top of the regular one) a debt accepts. Fees and other extras are always allowed.</summary>
[Flags]
public enum ExtraPaymentKinds
{
    None = 0,
    Principal = 1,
    Escrow = 2
}

/// <summary>What an extra debt payment goes toward.</summary>
public enum ExtraPaymentKind
{
    /// <summary>Principal only: lowers the balance (by the full amount when it clears) and shortens the payoff.</summary>
    Principal = 1,

    /// <summary>Escrow: covers a tax or insurance shortage. Doesn't lower the balance.</summary>
    Escrow = 2,

    /// <summary>A late fee or other charge. Doesn't lower the balance.</summary>
    Other = 3
}

public enum PromoExpirationBehavior
{
    /// <summary>Interest simply starts accruing at InterestRate from the expiration date forward. Most bank cards.</summary>
    RevertToStandardRate = 0,

    /// <summary>
    /// If any balance remains at expiration, interest is retroactively charged (as a one-time lump sum) on
    /// PromoOriginalBalance at InterestRate for the promo's duration — typical of store-card "no interest if
    /// paid in full within N months" offers.
    /// </summary>
    DeferredInterest = 1
}

public enum DebtType
{
    Other = 0,
    CreditCard = 1,
    Mortgage = 2,
    AutoLoan = 3,
    StudentLoan = 4,
    PersonalLoan = 5,
    LineOfCredit = 6,
    /// <summary>A bill paid in installments that starts over each term, e.g. an insurance premium split into monthly
    /// payments that renews every 6 or 12 months.</summary>
    InstallmentPlan = 7
}

public class Debt
{
    public int Id { get; set; }
    public int UserId { get; set; }
    public int? GroupId { get; set; }
    public int GroupSortOrder { get; set; }
    public int? BankAccountId { get; set; }
    public string Name { get; set; } = string.Empty;
    public string? Lender { get; set; }
    public DebtType DebtType { get; set; } = DebtType.Other;
    public decimal Balance { get; set; }
    public decimal? CreditLimit { get; set; }   // only relevant for credit card and line of credit debt types
    public decimal InterestRate { get; set; }   // stored as fraction, e.g. 0.2199 = 21.99%
    public decimal MinimumPayment { get; set; }
    public bool IsFixedPayment { get; set; } = false; // when true, lender requires exact minimum — no extra payments allowed
    public PaymentFlexibility PaymentFlexibility { get; set; } = PaymentFlexibility.FullOnDueDate;

    /// <summary>Pay this much on every paycheck of <see cref="PerPaycheckIncomeId"/> (e.g. $250 each bi-weekly
    /// paycheck) instead of the monthly payment, straight from the account the paycheck lands in. Anything above the
    /// regular payment goes to principal. Not for debts in a payoff group (the group decides their payments).</summary>
    public decimal? PerPaycheckAmount { get; set; }
    public int? PerPaycheckIncomeId { get; set; }

    /// <summary>Paid per paycheck: an amount and an income are set, and it isn't in a payoff group.</summary>
    public bool PaysPerPaycheck => PerPaycheckAmount is > 0 && PerPaycheckIncomeId is not null && GroupId is null;

    /// <summary>Past due on the statement: missed payments plus late fees. Part of the balance, but owed now — getting
    /// current comes before extra principal anywhere. The user clears it once they're caught up.</summary>
    public decimal? PastDueAmount { get; set; }

    public bool IsPastDue => PastDueAmount is > 0;
    public ExtraPaymentKinds AcceptedExtraPayments { get; set; } = ExtraPaymentKinds.Principal;

    /// <summary>Extra principal is allowed: not a fixed payment, and the lender takes principal-only payments.
    /// Payoff strategies only put extra money toward debts where this is true.</summary>
    public bool AcceptsExtraPrincipal => !IsFixedPayment && AcceptedExtraPayments.HasFlag(ExtraPaymentKinds.Principal);

    /// <summary>The extra-payment kinds the Pay dialog offers for this debt (fees and other extras are always offered).</summary>
    public IEnumerable<ExtraPaymentKind> OfferedExtraPaymentKinds()
    {
        if (AcceptsExtraPrincipal) yield return ExtraPaymentKind.Principal;
        if (AcceptedExtraPayments.HasFlag(ExtraPaymentKinds.Escrow)) yield return ExtraPaymentKind.Escrow;
        yield return ExtraPaymentKind.Other;
    }
    public int? PaymentDayOfMonth { get; set; }
    public DateOnly? LastPaymentDate { get; set; }
    public DebtPaymentMethod PaymentMethod { get; set; } = DebtPaymentMethod.Manual;
    public DateOnly? PayoffDate { get; set; }
    public bool IsActive { get; set; } = true;
    public string? OwnerDisplayName { get; set; }
    public DateTime CreatedAt { get; set; }
    public DateTime UpdatedAt { get; set; }

    /// <summary>Promotional/introductory rate (stored as fraction, e.g. 0 = 0% APR). Null when no promo is set.</summary>
    public decimal? PromoInterestRate { get; set; }

    /// <summary>Last date the promo rate applies. Null when no promo is set.</summary>
    public DateOnly? PromoExpirationDate { get; set; }

    /// <summary>Date the promo rate started. Defaults to today when a promo is first entered if left blank.</summary>
    public DateOnly? PromoStartDate { get; set; }

    /// <summary>
    /// Balance the promo terms applied to, captured when the promo was entered — the base for a
    /// DeferredInterest lump-sum charge. Defaults to the current Balance if not specified.
    /// </summary>
    public decimal? PromoOriginalBalance { get; set; }

    public PromoExpirationBehavior PromoExpirationBehavior { get; set; } = PromoExpirationBehavior.RevertToStandardRate;

    /// <summary>
    /// Credit cards / lines of credit: pay off the bills charged to it in full each month, so each charge shows in the
    /// paying bank account's cash flow on the card's due date. Off = the charges are carried on the balance.
    /// </summary>
    public bool PayOffChargesMonthly { get; set; } = true;

    /// <summary>Assumed days from statement closing to the payment due date (US cards must give at least 21).</summary>
    public const int StatementToDueDays = 25;

    /// <summary>
    /// The card due date a charge made on <paramref name="chargeDate"/> is paid on: the statement closes about
    /// <see cref="StatementToDueDays"/> days before each due date, so the charge lands on the first due date at least
    /// that far after it. Example: due the 15th — a Nov 10 charge is due Dec 15, a Nov 22 charge Jan 15. Without a
    /// payment day, assume about a month later.
    /// </summary>
    public DateOnly CardPaymentDateFor(DateOnly chargeDate)
    {
        var earliest = chargeDate.AddDays(StatementToDueDays);
        if (PaymentDayOfMonth is not int day) return chargeDate.AddDays(30);
        var candidate = new DateOnly(earliest.Year, earliest.Month, Math.Min(day, DateTime.DaysInMonth(earliest.Year, earliest.Month)));
        if (candidate >= earliest) return candidate;
        var next = earliest.AddMonths(1);
        return new DateOnly(next.Year, next.Month, Math.Min(day, DateTime.DaysInMonth(next.Year, next.Month)));
    }

    /// <summary>Installment plans: the day the next term starts (the policy's renewal date). Each later term starts
    /// <see cref="TermMonths"/> after it.</summary>
    public DateOnly? RenewalDate { get; set; }

    /// <summary>Installment plans: how long a term is, in months (6 or 12 for most insurance).</summary>
    public int? TermMonths { get; set; }

    /// <summary>Installment plans: the expected total for the next term (the renewal premium), split into
    /// <see cref="InstallmentsPerTerm"/> payments.</summary>
    public decimal? RenewalPremium { get; set; }

    /// <summary>Installment plans: payments per term. Null: one a month for the whole term.</summary>
    public int? RenewalInstallments { get; set; }

    public bool IsInstallmentPlan => DebtType == DebtType.InstallmentPlan;

    /// <summary>An installment plan with enough set to project its next terms.</summary>
    public bool HasRenewal => IsInstallmentPlan && RenewalDate is not null && TermMonths is > 0 && RenewalPremium is > 0;

    /// <summary>Payments per term: as set, otherwise one a month for the term. Never more than the term's months.</summary>
    public int InstallmentsPerTerm => Math.Clamp(RenewalInstallments ?? TermMonths ?? 1, 1, Math.Max(1, TermMonths ?? 1));

    /// <summary>The regular payment of a renewed term: the premium split evenly (the last payment takes the cents).</summary>
    public decimal RenewalInstallmentAmount => RenewalPremium is > 0 ? Math.Round(RenewalPremium.Value / InstallmentsPerTerm, 2) : 0m;

    /// <summary>
    /// The payments of the terms after the current one: each term starts on the renewal date (then every
    /// <see cref="TermMonths"/> after), and its premium is paid in <see cref="InstallmentsPerTerm"/> monthly payments,
    /// the first on the first payment day on or after the term starts. Fees due that month go with each payment, as
    /// they do for the current term. Only payments from <paramref name="from"/> through <paramref name="to"/>.
    /// The current term's balance is paid by the regular schedule; this is only what comes after it.
    /// </summary>
    public List<RenewalPayment> RenewalSchedule(DateOnly from, DateOnly to)
    {
        var result = new List<RenewalPayment>();
        if (!HasRenewal) return result;
        var term = TermMonths!.Value;
        var count = InstallmentsPerTerm;
        var each = RenewalInstallmentAmount;
        for (var start = RenewalDate!.Value; start <= to; start = start.AddMonths(term))
        {
            var first = PaymentDayOfMonth is int day ? OnOrAfter(start, day) : start;
            for (var i = 0; i < count; i++)
            {
                var date = PaymentDayOfMonth is int d ? OnDay(first.AddMonths(i), d) : first.AddMonths(i);
                if (date > to) break;
                if (date < from) continue;
                var amount = i == count - 1 ? RenewalPremium!.Value - each * (count - 1) : each;
                var fees = Fees.Where(f => f.IsActive && f.IsDueIn(date.Month)).Sum(f => f.Amount);
                result.Add(new RenewalPayment(date, start, amount, fees));
            }
        }
        return result;
    }

    private static DateOnly OnDay(DateOnly month, int day) =>
        new(month.Year, month.Month, Math.Min(day, DateTime.DaysInMonth(month.Year, month.Month)));

    private static DateOnly OnOrAfter(DateOnly from, int day)
    {
        var candidate = OnDay(from, day);
        return candidate >= from ? candidate : OnDay(from.AddMonths(1), day);
    }

    /// <summary>
    /// Start the next term once it's billed: the premium is added to what's left of this one, the regular payment
    /// becomes the new term's installment (plus whatever is still owed from this term, spread over it), and the
    /// renewal moves a term on. The premium given is kept as the estimate for the term after.
    /// </summary>
    public void StartNextTerm(decimal premium, int installments)
    {
        if (!IsInstallmentPlan || RenewalDate is null || TermMonths is not > 0 || premium <= 0) return;
        installments = Math.Clamp(installments, 1, TermMonths.Value);
        var leftOver = Math.Max(0m, Balance);
        Balance = leftOver + premium;
        MinimumPayment = Math.Round(Balance / installments, 2);
        RenewalPremium = premium;
        RenewalInstallments = installments;
        RenewalDate = RenewalDate.Value.AddMonths(TermMonths.Value);
    }

    // Navigation — fees loaded separately by repository
    public List<DebtFee> Fees { get; set; } = [];
    public BankAccount? BankAccount { get; set; }

    /// <summary>Credit utilization ratio (Balance / CreditLimit). Null when CreditLimit is not set or zero.</summary>
    public decimal? CreditUsage => CreditLimit.HasValue && CreditLimit.Value > 0
        ? Math.Round(Balance / CreditLimit.Value, 4)
        : null;

    /// <summary>Amortized monthly average of all active fees (taxes, insurance, etc.), not counted toward
    /// balance reduction — a Yearly $1,200 fee contributes $100/mo here even though it only actually
    /// posts once a year (see DebtFee.IsDueIn for the real per-month cash-flow timing).</summary>
    public decimal TotalMonthlyFees => Fees.Where(f => f.IsActive).Sum(f => f.MonthlyEquivalent);

    /// <summary>Total monthly outflow: minimum payment + all active fees.</summary>
    public decimal TotalMonthlyPayment => MinimumPayment + TotalMonthlyFees;

    /// <summary>True while a promo rate is configured and today falls on/before its expiration date.</summary>
    public bool HasActivePromo(DateOnly asOf) =>
        PromoInterestRate.HasValue && PromoExpirationDate.HasValue && asOf <= PromoExpirationDate.Value;

    /// <summary>The rate that actually applies as of <paramref name="asOf"/> — the promo rate while active, InterestRate otherwise.</summary>
    public decimal EffectiveInterestRate(DateOnly asOf) => HasActivePromo(asOf) ? PromoInterestRate!.Value : InterestRate;

    /// <summary>True when a promo is active and expires within the next <paramref name="horizonMonths"/> months of <paramref name="asOf"/>.</summary>
    public bool IsPromoUrgent(DateOnly asOf, int horizonMonths) =>
        HasActivePromo(asOf) && PromoExpirationDate!.Value <= asOf.AddMonths(horizonMonths);

    /// <summary>Number of remaining monthly payment cycles that still fall at the promo rate, as of <paramref name="asOf"/>.</summary>
    public int PromoMonthsRemaining(DateOnly asOf)
    {
        if (!HasActivePromo(asOf)) return 0;
        int months = 0;
        while (asOf.AddMonths(months + 1) <= PromoExpirationDate!.Value) months++;
        return months;
    }

    /// <summary>
    /// Planning-only estimate: the flat monthly payment that would amortize this balance to exactly $0 by
    /// the promo's expiration date, at the promo rate (standard loan-amortization math; a plain Balance /
    /// months split when the rate is 0%). This is a projection, not a guarantee — it holds only if no new
    /// charges are added to the balance and every payment is made on schedule between now and expiration.
    /// Null unless a promo is currently active.
    /// </summary>
    public decimal? SuggestedPayoffByPromoExpiration(DateOnly asOf)
    {
        if (!HasActivePromo(asOf) || Balance <= 0) return null;
        var months = PromoMonthsRemaining(asOf);
        if (months <= 0) return Balance;
        var monthlyRate = PromoInterestRate!.Value / 12m;
        if (monthlyRate == 0m) return Math.Round(Balance / months, 2);
        // Standard amortization formula: payment = balance * rate / (1 - (1 + rate)^-months)
        var factor = 1m - (decimal)Math.Pow(1.0 + (double)monthlyRate, -months);
        return factor > 0 ? Math.Round(Balance * monthlyRate / factor, 2) : Math.Round(Balance / months, 2);
    }

    /// <summary>
    /// Estimated deferred-interest lump sum charged at promo expiration if the balance isn't cleared in time —
    /// only meaningful when PromoExpirationBehavior is DeferredInterest. Approximated as simple interest on
    /// PromoOriginalBalance (or current Balance if unset) at InterestRate for the promo's duration.
    /// </summary>
    public decimal EstimatedDeferredInterest
    {
        get
        {
            if (PromoExpirationBehavior != PromoExpirationBehavior.DeferredInterest
                || !PromoExpirationDate.HasValue || !PromoStartDate.HasValue)
                return 0m;
            var promoBalance = PromoOriginalBalance ?? Balance;
            var months = Math.Max(0, PromoExpirationDate.Value.DayNumber - PromoStartDate.Value.DayNumber) / 30.44m;
            return Math.Round(promoBalance * InterestRate * months / 12m, 2);
        }
    }

    /// <summary>Monthly interest accrued on the current balance, using today's effective rate (promo if active).</summary>
    public decimal MonthlyInterest => Math.Round(Balance * EffectiveInterestRate(DateOnly.FromDateTime(DateTime.Today)) / 12m, 2);

    /// <summary>Monthly interest at the standard (go-to) rate, ignoring any active promo — what accrues once the promo ends.</summary>
    public decimal StandardMonthlyInterest => Math.Round(Balance * InterestRate / 12m, 2);

    /// <summary>
    /// The slice of the minimum payment that actually reduces principal, at today's effective rate —
    /// MinimumPayment minus MonthlyInterest. Negative when the payment doesn't even cover interest
    /// (the balance is growing, not shrinking, despite payments being made).
    /// </summary>
    public decimal MonthlyPrincipalPortion => MinimumPayment - MonthlyInterest;

    /// <summary>Same breakdown as <see cref="MonthlyPrincipalPortion"/>, but at the standard rate instead of any active promo rate.</summary>
    public decimal StandardMonthlyPrincipalPortion => MinimumPayment - StandardMonthlyInterest;

    /// <summary>
    /// True when the minimum payment wouldn't cover interest at the standard rate. Checked against the
    /// standard rate always — even while a promo is temporarily keeping the effective rate low — so a card
    /// cushioned by a 0% intro offer still gets flagged before the rate reverts and the balance starts growing.
    /// </summary>
    public bool IsMinBelowInterest => Balance > 0 && InterestRate > 0 && MinimumPayment < StandardMonthlyInterest;

    /// <summary>
    /// Planning-only estimate: the interest-only monthly cost if this card were maxed out to its CreditLimit,
    /// at the standard rate. Meant for credit cards/lines of credit sitting at a $0 balance, where there's
    /// nothing yet to warn about but it's still useful to see what a suggested minimum payment might look like
    /// if the limit were used. Not a stored value and never affects any calculation — purely informational.
    /// </summary>
    public decimal? SuggestedMinPaymentAtFullLimit =>
        CreditLimit.HasValue && CreditLimit.Value > 0 && InterestRate > 0
            ? Math.Round(CreditLimit.Value * InterestRate / 12m, 2)
            : null;

    /// <summary>
    /// Next upcoming occurrence of PaymentDayOfMonth strictly after the later of today or LastPaymentDate.
    /// This prevents showing a date that has already been paid (including future-dated payments).
    /// Returns null when no payment day is configured.
    /// </summary>
    public DateOnly? NextPaymentDate
    {
        get
        {
            if (!PaymentDayOfMonth.HasValue) return null;
            var today = DateOnly.FromDateTime(DateTime.Today);
            // If the last payment was made on or after today, use that as the anchor so we skip past it
            var from = LastPaymentDate.HasValue && LastPaymentDate.Value >= today
                ? LastPaymentDate.Value
                : today.AddDays(-1);
            int day = Math.Min(PaymentDayOfMonth.Value, DateTime.DaysInMonth(from.Year, from.Month));
            var candidate = new DateOnly(from.Year, from.Month, day);
            if (candidate <= from)
            {
                var next = from.AddMonths(1);
                day = Math.Min(PaymentDayOfMonth.Value, DateTime.DaysInMonth(next.Year, next.Month));
                candidate = new DateOnly(next.Year, next.Month, day);
            }
            return candidate;
        }
    }
}

/// <summary>One payment of a renewed installment-plan term: when, which term (its start), the installment, and the fees
/// paid with it.</summary>
public record RenewalPayment(DateOnly Date, DateOnly TermStart, decimal Amount, decimal Fees);
