namespace MoneyWeb.Data.Models;

public class Bill
{
    public int Id { get; set; }
    public int UserId { get; set; }
    public string Name { get; set; } = string.Empty;
    public decimal Amount { get; set; }                     // estimated amount
    public BillFrequency Frequency { get; set; }
    public int DayDue { get; set; }                         // day-of-month (1–31)
    public int? AnnualMonth { get; set; }                   // 1–12; only used when Frequency = Annual
    public BillCategory Category { get; set; }
    public DebtPaymentMethod PaymentMethod { get; set; } = DebtPaymentMethod.Manual;
    public PaymentFlexibility PaymentFlexibility { get; set; } = PaymentFlexibility.FullOnDueDate;
    public int? BankAccountId { get; set; }
    public int? DebtId { get; set; }                       // credit card / line of credit it's charged to, instead of a bank account
    public DateOnly? CardChargesFrom { get; set; }         // first charge date that's on the card (set when linked to it)
    public DateOnly? CardPaidThrough { get; set; }         // latest card due date whose payoff of this bill was cleared/skipped
    public string? Notes { get; set; }
    public bool IsActive { get; set; } = true;
    public DateTime CreatedAt { get; set; }
    public DateTime UpdatedAt { get; set; }

    // Navigational — populated by join queries
    public string? BankAccountName { get; set; }
    public string? DebtName { get; set; }
    public DateOnly? LastOccurrenceDueDate { get; set; }   // most recent recorded occurrence

    /// <summary>Charged to a credit card / line of credit: no bank cash flow of its own — the card's payment covers it.</summary>
    public bool IsChargedToCard => DebtId.HasValue;

    /// <summary>Average monthly cost of this bill — e.g. an annual $120 bill is $10/mo, a weekly $10 bill ~$43.33/mo.</summary>
    public decimal MonthlyEquivalent => Math.Round(Frequency switch
    {
        BillFrequency.Weekly     => Amount * 52m / 12m,
        BillFrequency.BiWeekly   => Amount * 26m / 12m,
        BillFrequency.BiMonthly  => Amount / 2m,
        BillFrequency.Quarterly  => Amount / 3m,
        BillFrequency.SemiAnnual => Amount / 6m,
        BillFrequency.Annual     => Amount / 12m,
        _                        => Amount
    }, 2);

    /// <summary>Where the bill is paid from, for display.</summary>
    public string? PaymentAccountName => DebtName ?? BankAccountName;

    public DateOnly NextDueDate(DateOnly from)
    {
        return Frequency switch
        {
            BillFrequency.Weekly      => NextWeekday(from, DayDue),
            BillFrequency.BiWeekly    => NextWeekday(from, DayDue).AddDays(7),
            BillFrequency.Monthly     => NextMonthlyDate(from, DayDue),
            BillFrequency.BiMonthly   => NextMonthlyDate(from, DayDue),
            BillFrequency.Quarterly   => NextMonthlyDate(from, DayDue),
            BillFrequency.SemiAnnual  => NextMonthlyDate(from, DayDue),
            BillFrequency.Annual      => NextAnnualDate(from),
            _                         => NextMonthlyDate(from, DayDue)
        };
    }

    /// <summary>
    /// Returns the "from" date to use when projecting the NEXT occurrence after one has been recorded.
    /// If the canonical scheduled occurrence falls within half a period after the recorded due date (meaning the
    /// user recorded that period's bill early), we advance past it so projections don't repeat the same period.
    /// Example: monthly-on-16 bill, user enters Nov 13 → canonical = Nov 16 → returns Nov 17 → next = Dec 16.
    /// </summary>
    public DateOnly NextFromAfterOccurrence(DateOnly occurrenceDueDate)
    {
        var canonical = NextDueDate(occurrenceDueDate);
        return canonical <= occurrenceDueDate.AddDays(HalfPeriodDays)
            ? canonical.AddDays(1)
            : occurrenceDueDate.AddDays(1);
    }

    /// <summary>
    /// How far a recorded date may sit from a scheduled date and still count as that period's bill.
    /// Shared with the cash-flow sync so both agree on which period an entry belongs to.
    /// </summary>
    public int HalfPeriodDays => Frequency switch
    {
        BillFrequency.Weekly   => 3,
        BillFrequency.BiWeekly => 7,
        _                      => 15
    };

    /// <summary>
    /// The next due date to show for this bill: the period after its last recorded occurrence. For auto-draft
    /// bills a date already in the past is rolled forward to the next one from today — the bank pulled those
    /// automatically, so an unrecorded past draft isn't something still owed.
    /// </summary>
    public DateOnly UpcomingDueDate(DateOnly today)
    {
        var next = NextDueDate(NextFromAfterLastOccurrence(LastOccurrenceDueDate, today));
        return PaymentMethod == DebtPaymentMethod.AutoDraft && next < today ? NextDueDate(today) : next;
    }

    /// <summary>Convenience overload that handles the null (no occurrences recorded) case.</summary>
    public DateOnly NextFromAfterLastOccurrence(DateOnly? lastOccurrenceDueDate, DateOnly today)
        => lastOccurrenceDueDate.HasValue
            ? NextFromAfterOccurrence(lastOccurrenceDueDate.Value)
            : today;

    private static DateOnly NextMonthlyDate(DateOnly from, int day)
    {
        var candidate = new DateOnly(from.Year, from.Month, Math.Min(day, DateTime.DaysInMonth(from.Year, from.Month)));
        return candidate >= from ? candidate : candidate.AddMonths(1) is var next
            ? new DateOnly(next.Year, next.Month, Math.Min(day, DateTime.DaysInMonth(next.Year, next.Month)))
            : candidate;
    }

    private static DateOnly NextWeekday(DateOnly from, int dayOfWeek)
    {
        var d = from;
        while ((int)d.DayOfWeek != dayOfWeek % 7)
            d = d.AddDays(1);
        return d;
    }

    private DateOnly NextAnnualDate(DateOnly from)
    {
        int month = AnnualMonth ?? 1;
        int maxDay = DateTime.DaysInMonth(from.Year, month);
        var candidate = new DateOnly(from.Year, month, Math.Min(DayDue, maxDay));
        if (candidate >= from) return candidate;
        maxDay = DateTime.DaysInMonth(from.Year + 1, month);
        return new DateOnly(from.Year + 1, month, Math.Min(DayDue, maxDay));
    }
}

public class BillOccurrence
{
    public int Id { get; set; }
    public int? BillId { get; set; }        // null for one-off occurrences
    public int UserId { get; set; }
    public string? Name { get; set; }       // used for one-offs when BillId is null
    public int? SinkingFundId { get; set; } // the sinking fund that saved for this bill, if any
    public DateOnly DueDate { get; set; }
    public decimal EstimatedAmount { get; set; }
    public decimal? ActualAmount { get; set; }
    public BillOccurrenceStatus Status { get; set; }
    public DateOnly? PlannedPayDate { get; set; }
    public DateOnly? SubmittedDate { get; set; }

    /// <summary>When it was paid: set once it's confirmed (the cleared entry's date, else the date it was sent).</summary>
    public DateOnly? PaidDate { get; set; }

    /// <summary>The bill's own invoice or statement number, when it has one.</summary>
    public string? InvoiceNumber { get; set; }
    public string? Notes { get; set; }
    public DateTime CreatedAt { get; set; }
    public DateTime UpdatedAt { get; set; }

    // Populated by join queries
    public string? BillName { get; set; }

    /// <summary>Display name — uses BillName from the join for recurring, or Name for one-offs.</summary>
    public string DisplayName => BillName ?? Name ?? "(unnamed)";
    public bool IsOneOff => BillId is null;
}

public enum BillFrequency
{
    Weekly,
    BiWeekly,
    Monthly,
    BiMonthly,
    Quarterly,
    SemiAnnual,
    Annual
}

public enum BillCategory
{
    Utilities,
    Insurance,
    Subscriptions,
    Phone,
    Internet,
    Housing,
    Transportation,
    Medical,
    Entertainment,
    Other
}

public enum BillOccurrenceStatus
{
    Estimated,
    Received,
    Submitted,
    Confirmed
}
