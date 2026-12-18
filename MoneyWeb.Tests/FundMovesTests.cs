using MoneyWeb.Data.Models;
using MoneyWeb.Data.Services;

namespace MoneyWeb.Tests;

/// <summary>Sinking funds kept in savings, filled check by check, and paid from checking.</summary>
public class FundMovesTests
{
    private static readonly DateOnly Today = new(2026, 12, 18);
    private const int Checking = 1, Savings = 3;

    private static BankAccount Account(int id, AccountType type, bool setAside = false) =>
        new() { Id = id, Name = id == Checking ? "Wells Fargo" : "Ally Savings", AccountType = type, IsSetAsideAccount = setAside };

    private static Income Job(DateOnly next) => new()
    {
        Id = 1, Name = "Job", EstimatedAmount = 2000, Frequency = IncomeFrequency.BiWeekly, NextPaymentDate = next,
        BankAccountId = Checking, IsActive = true, IncludeInPlan = true
    };

    private static SinkingFund Fund(int id, decimal target, DateOnly due, decimal saved = 0) => new()
    {
        Id = id, Name = $"Fund {id}", TargetAmount = target, NextDueDate = due, CurrentSaved = saved,
        Frequency = SinkingFundFrequency.Annual, BankAccountId = Savings, PaidFromAccountId = Checking, IsActive = true
    };

    [Fact]
    public void A_fund_in_an_account_no_check_lands_in_is_filled_by_payday_moves()
    {
        var incomes = new List<Income> { Job(Today) };
        Assert.True(FundMoves.FilledByPaydayMoves(Fund(1, 666, new(2027, 1, 1)), Account(Savings, AccountType.Savings), incomes));
        // Kept where the check lands: nothing to move.
        var inChecking = Fund(2, 100, new(2027, 3, 1));
        inChecking.BankAccountId = Checking;
        Assert.False(FundMoves.FilledByPaydayMoves(inChecking, Account(Checking, AccountType.Checking), incomes));
        // A set-aside account plans its own way.
        Assert.False(FundMoves.FilledByPaydayMoves(Fund(3, 100, new(2027, 3, 1)), Account(Savings, AccountType.Savings, setAside: true), incomes));
    }

    [Fact]
    public void Money_moved_in_fills_the_soonest_due_fund_first()
    {
        var tax = Fund(2, 531.06m, new(2027, 6, 5), saved: 500);
        var fee = Fund(1, 666, new(2027, 1, 1), saved: 600);

        var split = FundMoves.Fill([tax, fee], 100, Today);

        Assert.Equal(68.94m, split.Single(s => s.FundId == 1).Amount);
        Assert.Equal(31.06m, split.Single(s => s.FundId == 2).Amount);
    }

    [Fact]
    public void A_move_on_or_after_the_day_a_funds_bill_is_paid_goes_to_the_other_funds()
    {
        var tax = Fund(2, 531.06m, new(2027, 6, 5));
        var fee = Fund(1, 666, new(2027, 1, 1));
        var bill = new BillOccurrence { SinkingFundId = 1, DueDate = new(2027, 1, 1), PlannedPayDate = Today, EstimatedAmount = 666, Status = BillOccurrenceStatus.Received };

        var split = FundMoves.Fill([tax, fee], 14, Today, [bill]);

        Assert.Equal([(2, 14m)], split);
    }

    [Fact]
    public void Fund_obligation_moves_to_its_account_at_its_normal_pace()
    {
        var service = new PaycheckPlanService(null!, null!, null!, null!, null!, null!, null!, null!, null!, new DebtPayoffService());
        var fee = Fund(1, 666, new(2027, 1, 1));   // due in two weeks: the worked-out contribution would be all of it

        var obligations = service.BuildObligations(Today, [], [], [], [fee], incomes: [Job(Today)],
            accounts: [Account(Checking, AccountType.Checking), Account(Savings, AccountType.Savings)]);

        var o = obligations.Single(x => x.Kind == ObligationKind.SinkingFund);
        Assert.Equal(Savings, o.MoveToAccountId);
        Assert.Equal(55.50m, o.Monthly);   // $666 a year
    }

    [Fact]
    public void Checks_catch_up_so_the_envelope_is_full_when_the_money_moves_out_to_pay()
    {
        var obligations = new List<Obligation>
        {
            new(ObligationKind.SinkingFund, 2, "Tax", 44.26m, PlanAction.SetAside, new(2027, 2, 5), Savings)
        };
        var cash = new Dictionary<int, SetAsideCash>
        {
            // Nothing saved; the saved money moves to checking on Feb 2 to pay $531.06.
            [Savings] = new(0, [(new DateOnly(2027, 2, 2), -531.06m)])
        };

        var moves = PaycheckPlanService.PlanMoves([Job(Today)], obligations, 4333.33m, Today, Today.AddMonths(3), cash);

        var before = moves.Where(m => m.Date < new DateOnly(2027, 2, 2)).ToList();
        Assert.NotEmpty(before);
        Assert.True(before.Sum(m => m.Amount) >= 531.06m);
        Assert.All(moves, m => Assert.Equal(Savings, m.AccountId));
    }

    [Fact]
    public void A_fund_bill_still_to_pay_sets_when_the_money_is_needed_and_moves_in_count()
    {
        var fee = Fund(1, 666, new(2027, 1, 1), saved: 100);
        var bill = new BillOccurrence { Id = 9, SinkingFundId = 1, DueDate = new(2027, 1, 1), PlannedPayDate = new(2026, 12, 28), EstimatedAmount = 666, Status = BillOccurrenceStatus.Received };
        CashFlowTransaction[] pending =
        [
            new() { BankAccountId = Savings, TransactionDate = new(2026, 12, 19), Amount = 300, Category = TransactionCategory.SetAsideTransfer },
            new() { BankAccountId = Savings, TransactionDate = new(2027, 1, 2), Amount = 300, Category = TransactionCategory.SetAsideTransfer }
        ];

        var e = Assert.Single(PlanTimeline.FundsAsEnvelopes([fee], pending, new HashSet<int> { Savings }, [bill]));

        Assert.Equal(new DateOnly(2026, 12, 28), e.Due);
        Assert.Equal(400m, e.ByDueDate);   // the Jan 2 move comes too late
        Assert.Equal(266m, e.Short);
        Assert.Equal(Checking, e.PayFromAccountId);
    }

    [Fact]
    public void No_check_left_before_a_short_fund_suggests_paying_the_rest_from_checking()
    {
        List<TimelineAccount> accounts =
        [
            new(Checking, "Wells Fargo", TimelineRole.Spending, 7847.15m, 1000),
            new(Savings, "Ally Savings", TimelineRole.Savings, 62.02m, 1000)
        ];
        var fee = new Envelope(Savings, "Maintenance Fee", Today, 666, 0, 0, IsFund: true, PayFromAccountId: Checking);
        var check = new PaycheckAllocation(new Paycheck(Today.AddDays(1), "Job", 2000, false, IncomeId: 1, BankAccountId: Checking), 0.5m, []);

        var tl = PlanTimeline.Build(Today, Today.AddDays(62), accounts,
            [new CashFlowTransaction { Id = 1, BankAccountId = Checking, TransactionDate = Today, Amount = -666, Description = "Maintenance Fee 2027", Category = TransactionCategory.Bill, IsProjected = true }],
            new PaycheckPlan { Today = Today, Paychecks = [check] }, [fee]);

        var e = Assert.Single(tl.FundEnvelopes);
        Assert.False(e.NoteIsWarning);
        Assert.Contains("pay the $666.00 it's short from Wells Fargo", e.Note);
    }

    [Fact]
    public void No_check_left_and_checking_cannot_cover_it_warns()
    {
        List<TimelineAccount> accounts = [new(Checking, "Wells Fargo", TimelineRole.Spending, 500, 1000)];
        var fee = new Envelope(Savings, "Maintenance Fee", Today, 666, 0, 0, IsFund: true, PayFromAccountId: Checking);

        var tl = PlanTimeline.Build(Today, Today.AddDays(62), accounts,
            [new CashFlowTransaction { Id = 1, BankAccountId = Checking, TransactionDate = Today, Amount = -666, Description = "Maintenance Fee 2027", Category = TransactionCategory.Bill, IsProjected = true }],
            new PaycheckPlan { Today = Today }, [fee]);

        var e = Assert.Single(tl.FundEnvelopes);
        Assert.True(e.NoteIsWarning);
        Assert.Contains("can't cover", e.Note);
    }
}
