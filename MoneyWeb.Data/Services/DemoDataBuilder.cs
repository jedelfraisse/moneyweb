using MoneyWeb.Data.Models;
using MoneyWeb.Data.Repositories.Interfaces;

namespace MoneyWeb.Data.Services;

public interface IDemoDataBuilder
{
    /// <summary>Wipes the demo profile's data and fills it again with example data dated around <paramref name="today"/>.</summary>
    Task RebuildAsync(int demoUserId, DateOnly today);
}

/// <summary>
/// Example data for a demo profile (#110): a made-up two-income household with something to show on every page.
/// Everything is fictional and placed relative to today, so a rebuild on any day lines up the same way: paydays coming
/// up, bills due soon, a big bill the set-aside account has to catch up on, a past-due debt, a card on a promo rate,
/// a debt paid every check, sinking funds ahead and behind, a loan to family, a kid's piggy bank, and some history.
/// It goes through the same repositories and projection services as the pages, so cash flow is built the normal way.
/// </summary>
public class DemoDataBuilder(
    IUserRepository users,
    IBankAccountRepository accounts,
    IIncomeRepository incomes,
    IBillRepository bills,
    IDebtRepository debts,
    IDebtGroupRepository groups,
    ISinkingFundRepository funds,
    ILoanRepository loans,
    IKidRepository kids,
    ICashFlowRepository cashFlow,
    IDebtProjectionService debtProjection,
    ISinkingFundProjectionService fundProjection,
    IBillCashFlowSyncService billSync,
    IPaycheckPlanService plan,
    IBillPaymentService billPayments,
    ICashFlowActionService cashFlowActions) : IDemoDataBuilder
{
    private const int HorizonMonths = 12;
    private DateOnly _today;

    public async Task RebuildAsync(int demoUserId, DateOnly today)
    {
        if (await users.GetByIdAsync(demoUserId) is not { IsDemo: true })
            throw new InvalidOperationException("Only demo profiles can be rebuilt.");
        await users.ClearUserDataAsync(demoUserId);
        _today = today;
        var u = demoUserId;

        // ── Bank accounts ──
        var checking = await accounts.CreateAsync(new BankAccount
        {
            UserId = u, Name = "Everyday Checking", AccountType = AccountType.Checking, CurrentBalance = 1180m,
            MinimumBalance = 250m, BelowMinimumFee = 12m, AnnualPercentageYield = 0.05m
        });
        var billsAccount = await accounts.CreateAsync(new BankAccount
        {
            UserId = u, Name = "Bills Account", AccountType = AccountType.Checking, CurrentBalance = 640m, IsSetAsideAccount = true
        });
        var savings = await accounts.CreateAsync(new BankAccount
        {
            UserId = u, Name = "High-Yield Savings", AccountType = AccountType.Savings, CurrentBalance = 1850m,
            AnnualPercentageYield = 3.9m, MinimumBalance = 500m
        });

        // ── Income: two earners on different schedules, side work left out of the plan, a yearly bonus ──
        var alex = new Income
        {
            UserId = u, Name = "Alex – Northwind Logistics", IncomeType = IncomeType.Salary, EstimatedAmount = 2150m,
            Frequency = IncomeFrequency.BiWeekly, NextPaymentDate = NextWeekday(today, DayOfWeek.Friday), BankAccountId = checking
        };
        var sam = new Income
        {
            UserId = u, Name = "Sam – Lakeside Clinic", IncomeType = IncomeType.Hourly, IsVariable = true, EstimatedAmount = 1640m,
            Frequency = IncomeFrequency.SemiMonthly, NextPaymentDate = NextSemiMonthly(today), BankAccountId = checking
        };
        var side = new Income
        {
            UserId = u, Name = "Weekend photography", IncomeType = IncomeType.Other, IsVariable = true, EstimatedAmount = 300m,
            Frequency = IncomeFrequency.Monthly, NextPaymentDate = NextDay(today, 20), BankAccountId = savings, IncludeInPlan = false,
            Notes = "Irregular, so it's left out of the plan."
        };
        var bonus = new Income
        {
            UserId = u, Name = "Alex – yearly bonus", IncomeType = IncomeType.Other, EstimatedAmount = 1800m,
            Frequency = IncomeFrequency.Yearly, NextPaymentDate = today.AddDays(45), BankAccountId = checking
        };
        foreach (var i in new[] { alex, sam, side, bonus })
            i.Id = await incomes.CreateAsync(i);

        // ── Debts: a mortgage paid from the set-aside account, two cards in a payoff group, a car loan paid every
        //    Alex check, and a medical plan that's past due ──
        var mortgage = await debts.CreateAsync(new Debt
        {
            UserId = u, Name = "Home mortgage", Lender = "Harbor Home Loans", DebtType = DebtType.Mortgage, Balance = 212400m,
            InterestRate = 0.0425m, MinimumPayment = 1180m, PaymentDayOfMonth = 1, BankAccountId = billsAccount,
            PaymentMethod = DebtPaymentMethod.AutoDraft, IsFixedPayment = false, AcceptedExtraPayments = ExtraPaymentKinds.Principal | ExtraPaymentKinds.Escrow
        });
        await debts.CreateFeeAsync(new DebtFee { DebtId = mortgage, UserId = u, Name = "Property tax (escrow)", Amount = 210m, Category = DebtFeeCategory.PropertyTax });
        await debts.CreateFeeAsync(new DebtFee { DebtId = mortgage, UserId = u, Name = "Homeowners insurance (escrow)", Amount = 95m, Category = DebtFeeCategory.HomeownersInsurance });

        var cardGroup = await groups.CreateAsync(new DebtGroup
        {
            UserId = u, Name = "Credit cards", BankAccountId = checking, Strategy = PayoffStrategy.Avalanche, MonthlyBudget = 300m,
            Notes = "Minimums on both; the extra goes to the highest rate, then rolls over when it's paid off."
        });
        var visa = await debts.CreateAsync(new Debt
        {
            UserId = u, GroupId = cardGroup, GroupSortOrder = 0, Name = "Rewards Visa", Lender = "Summit Bank", DebtType = DebtType.CreditCard,
            Balance = 3850m, CreditLimit = 6000m, InterestRate = 0.2199m, MinimumPayment = 95m, PaymentDayOfMonth = 18,
            PayOffChargesMonthly = true
        });
        await debts.CreateAsync(new Debt
        {
            UserId = u, GroupId = cardGroup, GroupSortOrder = 1, Name = "Furniture store card", Lender = "HomeStyle Credit", DebtType = DebtType.CreditCard,
            Balance = 1240m, CreditLimit = 2000m, InterestRate = 0.2699m, MinimumPayment = 45m, PaymentDayOfMonth = 25,
            PromoInterestRate = 0m, PromoStartDate = today.AddMonths(-7), PromoExpirationDate = today.AddMonths(5),
            PromoOriginalBalance = 1800m, PromoExpirationBehavior = PromoExpirationBehavior.DeferredInterest, PayOffChargesMonthly = false
        });

        await debts.CreateAsync(new Debt
        {
            UserId = u, Name = "Car loan", Lender = "Riverside Credit Union", DebtType = DebtType.AutoLoan, Balance = 14300m,
            InterestRate = 0.064m, MinimumPayment = 365m, PaymentDayOfMonth = 10, BankAccountId = checking,
            PaymentFlexibility = PaymentFlexibility.PartsEarly, PerPaycheckAmount = 200m, PerPaycheckIncomeId = alex.Id
        });
        var medical = await debts.CreateAsync(new Debt
        {
            UserId = u, Name = "Hospital payment plan", Lender = "Valley Medical Center", DebtType = DebtType.PersonalLoan, Balance = 1650m,
            InterestRate = 0m, MinimumPayment = 75m, PaymentDayOfMonth = 22, BankAccountId = checking, PastDueAmount = 150m,
            IsFixedPayment = true
        });
        await incomes.SetPaidFromAsync(u, PlanItemType.Debt, medical, [sam.Id]);

        // ── Bills ──
        var billIds = new List<int>
        {
            await AddBillAsync(u, "Electric", 145m, BillFrequency.Monthly, BillCategory.Utilities, NextDay(today, 12), checking,
                DebtPaymentMethod.AutoDraft, notes: "Varies by season."),
            await AddBillAsync(u, "Water & sewer", 68m, BillFrequency.BiMonthly, BillCategory.Utilities, NextDay(today, 5), checking),
            await AddBillAsync(u, "Car insurance", 690m, BillFrequency.Annual, BillCategory.Insurance, today.AddMonths(4), billsAccount),
            await AddBillAsync(u, "Phone plan", 110m, BillFrequency.Monthly, BillCategory.Phone, NextDay(today, 8), checking,
                DebtPaymentMethod.AutoDraft, flexibility: PaymentFlexibility.PartsEarly),
            await AddBillAsync(u, "Gym", 40m, BillFrequency.Monthly, BillCategory.Entertainment, NextDay(today, 3), checking),
            await AddBillAsync(u, "Internet", 75m, BillFrequency.Monthly, BillCategory.Internet, NextDay(today, 14), null, cardId: visa),
            await AddBillAsync(u, "Streaming", 18m, BillFrequency.Monthly, BillCategory.Subscriptions, NextDay(today, 21), null, cardId: visa),
        };
        await incomes.SetPaidFromAsync(u, PlanItemType.Bill, billIds[3], [sam.Id]);   // Sam's paychecks pay the phone

        // One-off bills: one coming up, one already overdue.
        var registration = await bills.CreateOccurrenceAsync(new BillOccurrence
        {
            UserId = u, Name = "Car registration", DueDate = today.AddDays(18), EstimatedAmount = 165m, ActualAmount = 165m,
            Status = BillOccurrenceStatus.Received
        });
        var dentist = await bills.CreateOccurrenceAsync(new BillOccurrence
        {
            UserId = u, Name = "Dentist visit", DueDate = today.AddDays(-4), EstimatedAmount = 85m, ActualAmount = 85m,
            Status = BillOccurrenceStatus.Received, Notes = "Overdue: pay it or mark it handled."
        });

        // ── Sinking funds: one saved in the set-aside account, one on track, one behind ──
        var holidayFund = new SinkingFund
        {
            UserId = u, Name = "Holidays & gifts", TargetAmount = 900m, Frequency = SinkingFundFrequency.Annual,
            NextDueDate = today.AddMonths(10), CurrentSaved = 150m, BankAccountId = savings, FundingAccountId = checking
        };
        var repairsFund = new SinkingFund
        {
            UserId = u, Name = "Car repairs", TargetAmount = 1200m, Frequency = SinkingFundFrequency.Annual,
            NextDueDate = today.AddMonths(6), CurrentSaved = 700m, BankAccountId = savings, FundingAccountId = checking
        };
        var vetFund = new SinkingFund
        {
            UserId = u, Name = "Pet checkups", TargetAmount = 360m, Frequency = SinkingFundFrequency.Annual,
            NextDueDate = today.AddMonths(3), CurrentSaved = 60m, BankAccountId = billsAccount, SaveInSetAsideAccount = true
        };
        foreach (var f in new[] { holidayFund, repairsFund, vetFund })
            f.Id = await funds.CreateAsync(f);

        // ── A loan to family ──
        var loanId = await loans.CreateAsync(new Loan
        {
            UserId = u, Borrower = "Jordan (brother)", Description = "Moving costs", OriginalPrincipal = 1500m, Principal = 1500m,
            InterestRate = 0m, AmountRepaid = 400m, LoanDate = today.AddMonths(-4), ExpectedRepaymentDate = today.AddMonths(6)
        });
        await loans.AddTransactionAsync(new LoanTransaction { LoanId = loanId, UserId = u, TransactionDate = today.AddMonths(-2), Type = LoanTransactionType.Payment, Amount = 200m, Notes = "First payment" });
        await loans.AddTransactionAsync(new LoanTransaction { LoanId = loanId, UserId = u, TransactionDate = today.AddMonths(-1), Type = LoanTransactionType.Payment, Amount = 200m });

        // ── A kid's piggy bank ──
        var riley = await kids.CreateKidAsync(new Kid { UserId = u, Name = "Riley", ColorHex = "#6f42c1" });
        await kids.CreateChoreAsync(new Chore { KidId = riley, UserId = u, Name = "Feed the dog", RewardAmount = 2m, Frequency = ChoreFrequency.Weekly });
        await kids.CreateChoreAsync(new Chore { KidId = riley, UserId = u, Name = "Tidy room", RewardAmount = 3m, Frequency = ChoreFrequency.Weekly });
        await kids.AddTransactionAsync(new KidTransaction { KidId = riley, UserId = u, TransactionDate = today.AddDays(-40), Amount = 25m, Description = "Birthday money", ContributorName = "Grandma", Source = KidTransactionSource.Deposit });
        await kids.AddTransactionAsync(new KidTransaction { KidId = riley, UserId = u, TransactionDate = today.AddDays(-10), Amount = -8m, Description = "Book fair", Source = KidTransactionSource.Withdrawal });

        // ── Cash flow: built by the same services the pages use ──
        foreach (var i in new[] { alex, sam, side, bonus })
            await cashFlow.BulkInsertProjectedAsync(IncomeProjection.Schedule(i, u, today, HorizonMonths));
        foreach (var d in await debts.GetAllAsync(u))
            if (d.GroupId is null) await debtProjection.PushDebtAsync(d.Id, u);
        await debtProjection.PushGroupAsync(cardGroup, u);
        foreach (var f in new[] { holidayFund, repairsFund, vetFund })
            await fundProjection.PushAsync(f, u, HorizonMonths);
        await billSync.SyncAllAsync(u);
        await plan.PushSetAsideTransfersAsync(u);
        foreach (var (occurrenceId, amount, payOn) in new[] { (registration, 165m, today.AddDays(18)), (dentist, 85m, today.AddDays(-4)) })
            if (await bills.GetOccurrenceByIdAsync(occurrenceId, u) is { } occurrence)
                await billPayments.AddToCashFlowAsync(occurrence, checking, payOn, amount, u);

        // Everyday spending, so "safe to spend" and the balance chart look lived-in.
        for (var week = 0; week < 8; week++)
            await cashFlow.InsertManualAsync(new CashFlowTransaction
            {
                UserId = u, BankAccountId = checking, TransactionDate = NextWeekday(today, DayOfWeek.Saturday).AddDays(7 * week),
                Description = "Groceries & gas", Amount = -180m, Category = TransactionCategory.Other
            });

        // A little history: a pending item from last month (Catch up has something to show) and cleared entries.
        await cashFlow.InsertManualAsync(new CashFlowTransaction
        {
            UserId = u, BankAccountId = checking, TransactionDate = new DateOnly(today.Year, today.Month, 1).AddDays(-6),
            Description = "Pharmacy (still pending)", Amount = -34.50m, Category = TransactionCategory.Other
        });
        foreach (var (daysAgo, description, amount) in new[] { (3, "Coffee shop", -6.75m), (6, "Hardware store", -42.18m), (9, "Gas", -48.00m) })
        {
            var t = new CashFlowTransaction
            {
                UserId = u, BankAccountId = checking, TransactionDate = today.AddDays(-daysAgo), Description = description,
                Amount = amount, Category = TransactionCategory.Other
            };
            await cashFlow.InsertManualAsync(t);
        }
        // Cleared the way the ✓ button does it: the entry leaves the list and shows under "Recent actions" (undoable).
        foreach (var t in (await cashFlow.GetForAccountAsync(checking, u, today.AddDays(-10), today.AddDays(-1)))
                 .Where(t => t.Description is "Coffee shop" or "Hardware store" or "Gas")
                 .OrderBy(t => t.TransactionDate))
            await cashFlowActions.ClearAsync(t, u);
    }

    private async Task<int> AddBillAsync(int userId, string name, decimal amount, BillFrequency frequency, BillCategory category,
        DateOnly nextDue, int? accountId, DebtPaymentMethod method = DebtPaymentMethod.Manual,
        PaymentFlexibility flexibility = PaymentFlexibility.FullOnDueDate, int? cardId = null, string? notes = null)
    {
        var bill = new Bill
        {
            UserId = userId, Name = name, Amount = amount, Frequency = frequency, Category = category,
            DayDue = frequency is BillFrequency.Weekly or BillFrequency.BiWeekly ? (int)nextDue.DayOfWeek : nextDue.Day,
            AnnualMonth = frequency == BillFrequency.Annual ? nextDue.Month : null,
            PaymentMethod = method, PaymentFlexibility = flexibility, BankAccountId = cardId is null ? accountId : null,
            DebtId = cardId, CardChargesFrom = cardId is null ? null : _today, Notes = notes
        };
        return await bills.CreateAsync(bill);
    }

    /// <summary>The next <paramref name="day"/> of a month after today.</summary>
    public static DateOnly NextDay(DateOnly today, int day)
    {
        for (var m = 0; m < 2; m++)
        {
            var month = today.AddMonths(m);
            var d = new DateOnly(month.Year, month.Month, Math.Min(day, DateTime.DaysInMonth(month.Year, month.Month)));
            if (d > today) return d;
        }
        return today.AddMonths(1);
    }

    /// <summary>The next 1st or 15th after today.</summary>
    public static DateOnly NextSemiMonthly(DateOnly today) =>
        today.Day < 15 ? new DateOnly(today.Year, today.Month, 15) : new DateOnly(today.Year, today.Month, 1).AddMonths(1);

    /// <summary>The next <paramref name="day"/> of the week after today (never today).</summary>
    public static DateOnly NextWeekday(DateOnly today, DayOfWeek day)
    {
        var ahead = ((int)day - (int)today.DayOfWeek + 7) % 7;
        return today.AddDays(ahead == 0 ? 7 : ahead);
    }
}
