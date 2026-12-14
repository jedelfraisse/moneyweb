using MoneyWeb.Data.Models;
using MoneyWeb.Data.Services;

namespace MoneyWeb.Tests;

public class SetAsideAccountTests
{
    private static readonly DateOnly Today = new(2026, 12, 8);
    private const int Checking = 1, Ally = 3;

    private static PaycheckPlanService Service() =>
        new(null!, null!, null!, null!, null!, null!, null!, null!, null!, new DebtPayoffService());

    [Fact]
    public void Bills_and_debts_paid_from_a_set_aside_account_are_moved_there()
    {
        var house = new Debt { Id = 1, Name = "House", Balance = 200000, MinimumPayment = 2730.26m, IsActive = true, BankAccountId = Ally };
        var car = new Debt { Id = 2, Name = "Car", Balance = 9000, MinimumPayment = 400, IsActive = true, GroupId = 7 };
        var group = new DebtGroup { Id = 7, Name = "Loans", BankAccountId = Ally };
        Bill[] bills =
        [
            new() { Id = 1, Name = "Water", Amount = 80, Frequency = BillFrequency.Monthly, DayDue = 20, BankAccountId = Checking },
            new() { Id = 2, Name = "Insurance", Amount = 1200, Frequency = BillFrequency.Monthly, DayDue = 1, BankAccountId = Ally }
        ];

        var obligations = Service().BuildObligations(Today, bills, [house, car], [group], [], new HashSet<int> { Ally });

        Assert.Equal(Ally, obligations.Single(o => o.Name == "House").MoveToAccountId);
        Assert.Equal(Ally, obligations.Single(o => o.Name == "Car").MoveToAccountId);       // through its group's account
        Assert.Equal(Ally, obligations.Single(o => o.Name == "Insurance").MoveToAccountId);
        Assert.Null(obligations.Single(o => o.Name == "Water").MoveToAccountId);
    }

    [Fact]
    public void Each_paycheck_moves_its_share_on_payday()
    {
        Obligation[] obligations =
        [
            new(ObligationKind.Debt, 1, "House", 2000, PlanAction.SetAside, null, Ally),
            new(ObligationKind.Bill, 2, "Water", 100, PlanAction.SetAside, null)
        ];
        Income[] incomes =
        [
            new() { Id = 1, Name = "Job", EstimatedAmount = 3000, Frequency = IncomeFrequency.SemiMonthly, NextPaymentDate = new(2026, 12, 15), BankAccountId = Checking },
            new() { Id = 2, Name = "Katie", EstimatedAmount = 1000, Frequency = IncomeFrequency.SemiMonthly, NextPaymentDate = new(2026, 12, 15), BankAccountId = Checking }
        ];
        var names = new Dictionary<int, string> { [Checking] = "Wells Fargo", [Ally] = "Ally Savings" };

        var rows = PaycheckPlanService.SetAsideTransfers(9, incomes, obligations, PaycheckPlanService.PlannedMonthlyIncome(incomes),
            names, Today, new DateOnly(2026, 12, 31));

        // Planned income is $8,000 a month: Job carries 3/8 of the house ($750), Katie 1/8 ($250). Water stays in checking.
        Assert.Equal(4, rows.Count);
        var jobOut = rows.Single(r => r.ReferenceId == 1 && r.BankAccountId == Checking);
        Assert.Equal(-750m, jobOut.Amount);
        Assert.Equal(new DateOnly(2026, 12, 15), jobOut.TransactionDate);
        Assert.Equal(750m, rows.Single(r => r.ReferenceId == 1 && r.BankAccountId == Ally).Amount);
        Assert.Equal(-250m, rows.Single(r => r.ReferenceId == 2 && r.BankAccountId == Checking).Amount);
        Assert.All(rows, r => Assert.Equal(TransactionCategory.SetAsideTransfer, r.Category));
        Assert.Equal(0m, rows.Sum(r => r.Amount));
    }

    [Fact]
    public void No_transfer_for_a_paycheck_that_lands_in_the_set_aside_account_or_an_extra_paycheck()
    {
        Obligation[] obligations = [new(ObligationKind.Debt, 1, "House", 2000, PlanAction.SetAside, null, Ally)];
        Income[] incomes =
        [
            new() { Id = 1, Name = "Direct to Ally", EstimatedAmount = 1000, Frequency = IncomeFrequency.SemiMonthly, NextPaymentDate = new(2026, 12, 15), BankAccountId = Ally },
            // Bi-weekly: Jan 1, 15, 29 — the 29th is the month's third, an extra paycheck.
            new() { Id = 2, Name = "Bi-weekly", EstimatedAmount = 1000, Frequency = IncomeFrequency.BiWeekly, NextPaymentDate = new(2027, 1, 1), BankAccountId = Checking,
                    ExtraChecksShareBills = false }
        ];

        var rows = PaycheckPlanService.SetAsideTransfers(9, incomes, obligations, PaycheckPlanService.PlannedMonthlyIncome(incomes),
            new Dictionary<int, string>(), Today, new DateOnly(2027, 1, 31));

        Assert.DoesNotContain(rows, r => r.ReferenceId == 1);
        Assert.Equal([new DateOnly(2027, 1, 1), new DateOnly(2027, 1, 15)],
            rows.Where(r => r.Amount < 0).Select(r => r.TransactionDate).ToArray());
    }

    [Fact]
    public void An_extra_check_that_shares_the_bills_moves_its_share_and_the_others_move_less()
    {
        Obligation[] obligations = [new(ObligationKind.Debt, 1, "House", 2000, PlanAction.SetAside, null, Ally)];
        Income[] incomes =
        [
            new() { Id = 1, Name = "Direct to Ally", EstimatedAmount = 1000, Frequency = IncomeFrequency.SemiMonthly, NextPaymentDate = new(2026, 12, 15), BankAccountId = Ally },
            new() { Id = 2, Name = "Bi-weekly", EstimatedAmount = 1000, Frequency = IncomeFrequency.BiWeekly, NextPaymentDate = new(2027, 1, 1), BankAccountId = Checking }
        ];

        var rows = PaycheckPlanService.SetAsideTransfers(9, incomes, obligations, PaycheckPlanService.PlannedMonthlyIncome(incomes),
            new Dictionary<int, string>(), Today, new DateOnly(2027, 1, 31));

        // January's five checks ($5,000) share the $2,000: each $1,000 check carries $400, the third bi-weekly one too.
        var moves = rows.Where(r => r.Amount < 0).ToList();
        Assert.Equal([new DateOnly(2027, 1, 1), new DateOnly(2027, 1, 15), new DateOnly(2027, 1, 29)], moves.Select(r => r.TransactionDate).ToArray());
        Assert.All(moves, r => Assert.Equal(-400m, r.Amount));
    }

    [Fact]
    public void Plan_card_lists_the_move_per_account()
    {
        var allocation = new PaycheckAllocation(new Paycheck(Today, "Job", 3000, false), 0.375m,
        [
            new(new Obligation(ObligationKind.Debt, 1, "House", 2000, PlanAction.SetAside, null, Ally), 750),
            new(new Obligation(ObligationKind.Bill, 2, "Insurance", 100, PlanAction.SetAside, null, Ally), 37.5m),
            new(new Obligation(ObligationKind.Bill, 3, "Water", 100, PlanAction.SetAside, null), 37.5m)
        ]);

        var move = Assert.Single(allocation.Moves);
        Assert.Equal((Ally, 788m), move);                       // one lump sum, rounded up to whole dollars
        Assert.Equal(3000m - 825.5m, allocation.SafeToSpend);   // the extra 50 cents goes to the set-aside account too
    }

    [Fact]
    public void Transfers_are_rounded_up_to_whole_dollars()
    {
        Obligation[] obligations =
        [
            new(ObligationKind.Debt, 1, "House", 2730.26m, PlanAction.SetAside, null, Ally),
            new(ObligationKind.Bill, 2, "Insurance", 101.13m, PlanAction.SetAside, null, Ally)
        ];
        Income[] incomes = [new() { Id = 1, Name = "Job", EstimatedAmount = 3000, Frequency = IncomeFrequency.SemiMonthly, NextPaymentDate = new(2026, 12, 15), BankAccountId = Checking }];

        var rows = PaycheckPlanService.SetAsideTransfers(9, incomes, obligations, PaycheckPlanService.PlannedMonthlyIncome(incomes),
            new Dictionary<int, string>(), Today, new DateOnly(2026, 12, 20));

        // Half of each: $1,365.13 + $50.56 = $1,415.69, moved as $1,416.
        Assert.Equal([-1416m, 1416m], rows.Select(r => r.Amount).ToArray());
    }

    [Fact]
    public void One_paycheck_before_a_bill_moves_all_it_still_needs_then_moves_drop_back_to_the_share()
    {
        // The house is $2,730.26 on Dec 15 and Jan 15, paid from an empty Ally account. Two semi-monthly paychecks of
        // $3,750 ($7,500 a month): each one's share is 36.4%, $1,365.13 → $1,366.
        Obligation[] obligations = [new(ObligationKind.Debt, 1, "House", 2730.26m, PlanAction.SetAside, new DateOnly(2026, 12, 15), Ally)];
        Income[] incomes = [new() { Id = 1, Name = "Job", EstimatedAmount = 3750, Frequency = IncomeFrequency.SemiMonthly, NextPaymentDate = new(2026, 12, 15), BankAccountId = Checking }];
        var cash = new Dictionary<int, SetAsideCash>
        {
            [Ally] = new(0, [(new DateOnly(2026, 12, 15), -2730.26m), (new DateOnly(2027, 1, 15), -2730.26m), (new DateOnly(2027, 2, 15), -2730.26m)])
        };

        var moves = PaycheckPlanService.PlanMoves(incomes, obligations, PaycheckPlanService.PlannedMonthlyIncome(incomes),
            Today, new DateOnly(2027, 2, 28), cash);

        // Dec 15 is the only paycheck by Dec 15, so it moves the whole payment.
        var dec15 = moves.First();
        Assert.Equal(new DateOnly(2026, 12, 15), dec15.Date);
        Assert.Equal(2731m, dec15.Amount);
        Assert.Equal(2731m - 1366m, dec15.CatchUp);
        // Jan 1 and Jan 15 then share the January payment, and after that each moves just its share.
        Assert.Equal([1366m, 1366m, 1366m, 1366m], moves.Skip(1).Select(m => m.Amount).ToArray());
        Assert.All(moves.Skip(1), m => Assert.Equal(0m, m.CatchUp));
    }

    [Fact]
    public void Catch_up_is_split_across_the_paychecks_before_the_bill_and_never_takes_more_than_the_paycheck()
    {
        Obligation[] obligations = [new(ObligationKind.Bill, 1, "Insurance", 100, PlanAction.SetAside, new DateOnly(2027, 1, 20), Ally)];
        Income[] incomes = [new() { Id = 1, Name = "Job", EstimatedAmount = 1000, Frequency = IncomeFrequency.SemiMonthly, NextPaymentDate = new(2026, 12, 15), BankAccountId = Checking }];

        // $1,250 due Jan 20, three paychecks before it (Dec 15, Jan 1, Jan 15), each with a $50 share.
        var split = PaycheckPlanService.PlanMoves(incomes, obligations, 2000, Today, new DateOnly(2027, 1, 31),
            new Dictionary<int, SetAsideCash> { [Ally] = new(0, [(new DateOnly(2027, 1, 20), -1250m)]) });
        Assert.Equal([417m, 417m, 416m], split.Select(m => m.Amount).ToArray());   // $1,250 in all: earlier ones round up

        // $5,000 due Dec 20: only the Dec 15 paycheck comes before it, and it's $1,000.
        var capped = PaycheckPlanService.PlanMoves(incomes, obligations, 2000, Today, new DateOnly(2026, 12, 31),
            new Dictionary<int, SetAsideCash> { [Ally] = new(0, [(new DateOnly(2026, 12, 20), -5000m)]) });
        Assert.Equal(1000m, capped.First().Amount);
    }

    [Fact]
    public void A_move_the_user_already_cleared_or_kept_is_not_planned_again()
    {
        Obligation[] obligations = [new(ObligationKind.Debt, 1, "House", 2000, PlanAction.SetAside, null, Ally)];
        Income[] incomes = [new() { Id = 1, Name = "Job", EstimatedAmount = 2000, Frequency = IncomeFrequency.SemiMonthly, NextPaymentDate = new(2026, 12, 15), BankAccountId = Checking }];

        var moves = PaycheckPlanService.PlanMoves(incomes, obligations, 4000, Today, new DateOnly(2027, 1, 10),
            handled: (incomeId, date, _) => incomeId == 1 && date == new DateOnly(2026, 12, 15));

        Assert.Equal([new DateOnly(2027, 1, 1)], moves.Select(m => m.Date).ToArray());
    }

    [Fact]
    public void A_bill_paid_from_one_income_is_carried_only_by_its_paychecks()
    {
        // Job: $3,000 twice a month ($6,000); Katie: $1,000 twice a month ($2,000). Planned $8,000.
        Income[] incomes =
        [
            new() { Id = 1, Name = "Job", EstimatedAmount = 3000, Frequency = IncomeFrequency.SemiMonthly, NextPaymentDate = new(2026, 12, 15), BankAccountId = Checking },
            new() { Id = 2, Name = "Katie", EstimatedAmount = 1000, Frequency = IncomeFrequency.SemiMonthly, NextPaymentDate = new(2026, 12, 15), BankAccountId = Checking }
        ];
        Obligation[] obligations =
        [
            new(ObligationKind.Bill, 1, "Phone", 200, PlanAction.SetAside, null, PaidFromIncomeIds: [2]),
            new(ObligationKind.Bill, 2, "Water", 80, PlanAction.SetAside, null)
        ];
        var paychecks = PaycheckPlanService.Paychecks(incomes, Today, new DateOnly(2026, 12, 20));

        var plan = PaycheckPlanService.Allocate(paychecks, obligations, 8000, PaycheckPlanService.IncomeBasisFor(incomes));

        var job = plan.Single(a => a.Paycheck.IncomeId == 1);
        var katie = plan.Single(a => a.Paycheck.IncomeId == 2);
        Assert.DoesNotContain(job.Lines, l => l.Obligation.Name == "Phone");
        Assert.Equal(100m, katie.Lines.Single(l => l.Obligation.Name == "Phone").Amount);   // half of Katie's month
        Assert.Equal(30m, job.Lines.Single(l => l.Obligation.Name == "Water").Amount);      // 3/8 of $80, as before
        Assert.Equal(10m, katie.Lines.Single(l => l.Obligation.Name == "Water").Amount);
    }

    [Fact]
    public void A_sinking_fund_saved_in_the_set_aside_account_is_moved_there_on_payday_by_its_income()
    {
        var fund = new SinkingFund { Id = 4, Name = "Car insurance", TargetAmount = 1200, CurrentSaved = 0, MonthlyContribution = 100,
            NextDueDate = new DateOnly(2027, 6, 1), BankAccountId = Ally, SaveInSetAsideAccount = true, IsActive = true };
        PaidFromIncome[] paidFrom = [new() { ItemType = PlanItemType.SinkingFund, ItemId = 4, IncomeId = 1 }];
        var obligations = Service().BuildObligations(Today, [], [], [], [fund], new HashSet<int> { Ally }, paidFrom);
        var o = Assert.Single(obligations);
        Assert.Equal(Ally, o.MoveToAccountId);
        Assert.Equal([1], o.PaidFromIncomeIds!);

        Income[] incomes =
        [
            new() { Id = 1, Name = "Job", EstimatedAmount = 3000, Frequency = IncomeFrequency.SemiMonthly, NextPaymentDate = new(2026, 12, 15), BankAccountId = Checking },
            new() { Id = 2, Name = "Katie", EstimatedAmount = 1000, Frequency = IncomeFrequency.SemiMonthly, NextPaymentDate = new(2026, 12, 15), BankAccountId = Checking }
        ];
        var moves = PaycheckPlanService.PlanMoves(incomes, obligations, 8000, Today, new DateOnly(2026, 12, 20));
        var move = Assert.Single(moves);
        Assert.Equal((1, 50m), (move.IncomeId, move.Amount));   // Job's paychecks only, $50 each

        // Not ticked: the fund keeps its own contributions and isn't moved.
        fund.SaveInSetAsideAccount = false;
        Assert.Null(Service().BuildObligations(Today, [], [], [], [fund], new HashSet<int> { Ally }).Single().MoveToAccountId);
    }

    [Fact]
    public void A_paycheck_that_cant_cover_the_payment_is_flagged_with_what_is_still_short()
    {
        Obligation[] obligations = [new(ObligationKind.Bill, 1, "Insurance", 100, PlanAction.SetAside, null, Ally)];
        Income[] incomes = [new() { Id = 1, Name = "Job", EstimatedAmount = 1000, Frequency = IncomeFrequency.SemiMonthly, NextPaymentDate = new(2026, 12, 15), BankAccountId = Checking }];

        // $2,500 due Dec 31: Dec 15 is the only paycheck before it and moves its whole $1,000, $1,500 short.
        var moves = PaycheckPlanService.PlanMoves(incomes, obligations, 2000, Today, new DateOnly(2026, 12, 31),
            new Dictionary<int, SetAsideCash> { [Ally] = new(0, [(new DateOnly(2026, 12, 31), -2500m)]) });

        var dec15 = Assert.Single(moves);
        Assert.Equal(1000m, dec15.Amount);
        Assert.Equal(1500m, dec15.Uncovered);
        Assert.Equal(new DateOnly(2026, 12, 31), dec15.UncoveredDate);
    }

    [Fact]
    public void Two_paychecks_before_the_payment_split_it_and_only_the_last_one_is_flagged_if_still_short()
    {
        Obligation[] obligations = [new(ObligationKind.Bill, 1, "Insurance", 100, PlanAction.SetAside, null, Ally)];
        Income[] incomes = [new() { Id = 1, Name = "Job", EstimatedAmount = 1000, Frequency = IncomeFrequency.SemiMonthly, NextPaymentDate = new(2026, 12, 15), BankAccountId = Checking }];

        // $1,600 due Jan 10 (Dec 15 and Jan 1 before it): $800 each, nothing flagged.
        var split = PaycheckPlanService.PlanMoves(incomes, obligations, 2000, Today, new DateOnly(2027, 1, 12),
            new Dictionary<int, SetAsideCash> { [Ally] = new(0, [(new DateOnly(2027, 1, 10), -1600m)]) });
        Assert.Equal([800m, 800m], split.Select(m => m.Amount).ToArray());
        Assert.All(split, m => Assert.Equal(0m, m.Uncovered));

        // $2,600: both move everything and Jan 1, the last chance, is flagged $600 short.
        var tooMuch = PaycheckPlanService.PlanMoves(incomes, obligations, 2000, Today, new DateOnly(2027, 1, 12),
            new Dictionary<int, SetAsideCash> { [Ally] = new(0, [(new DateOnly(2027, 1, 10), -2600m)]) });
        Assert.Equal([1000m, 1000m], tooMuch.Select(m => m.Amount).ToArray());
        Assert.Equal([0m, 600m], tooMuch.Select(m => m.Uncovered).ToArray());
    }

    [Fact]
    public void An_item_paid_from_several_incomes_is_shared_among_just_those_by_size()
    {
        // Job $3,000 and Katie $1,000 semi-monthly; side work $500 monthly. Planned $8,500.
        Income[] incomes =
        [
            new() { Id = 1, Name = "Job", EstimatedAmount = 3000, Frequency = IncomeFrequency.SemiMonthly, NextPaymentDate = new(2026, 12, 15), BankAccountId = Checking },
            new() { Id = 2, Name = "Katie", EstimatedAmount = 1000, Frequency = IncomeFrequency.SemiMonthly, NextPaymentDate = new(2026, 12, 15), BankAccountId = Checking },
            new() { Id = 3, Name = "Side work", EstimatedAmount = 500, Frequency = IncomeFrequency.Monthly, NextPaymentDate = new(2026, 12, 15), BankAccountId = Checking }
        ];
        var debt = new Debt { Id = 9, Name = "Car", Balance = 9000, MinimumPayment = 400, IsActive = true };
        PaidFromIncome[] paidFrom =
        [
            new() { ItemType = PlanItemType.Debt, ItemId = 9, IncomeId = 1 },
            new() { ItemType = PlanItemType.Debt, ItemId = 9, IncomeId = 2 }
        ];
        var obligations = Service().BuildObligations(Today, [], [debt], [], [], null, paidFrom);
        var plan = PaycheckPlanService.Allocate(PaycheckPlanService.Paychecks(incomes, Today, new DateOnly(2026, 12, 20)), obligations,
            PaycheckPlanService.PlannedMonthlyIncome(incomes), PaycheckPlanService.IncomeBasisFor(incomes));

        // Job and Katie make $8,000 a month together: Job's paycheck carries 3/8 of $400, Katie's 1/8, side work none.
        Assert.Equal(150m, plan.Single(a => a.Paycheck.IncomeId == 1).Lines.Single().Amount);
        Assert.Equal(50m, plan.Single(a => a.Paycheck.IncomeId == 2).Lines.Single().Amount);
        Assert.Empty(plan.Single(a => a.Paycheck.IncomeId == 3).Lines);
    }

    [Fact]
    public void Chosen_incomes_no_longer_in_the_plan_fall_back_to_every_paycheck()
    {
        Income[] incomes = [new() { Id = 1, Name = "Job", EstimatedAmount = 2000, Frequency = IncomeFrequency.SemiMonthly, NextPaymentDate = new(2026, 12, 15), BankAccountId = Checking }];
        Obligation[] obligations = [new(ObligationKind.Bill, 1, "Phone", 100, PlanAction.SetAside, null, PaidFromIncomeIds: [42])];

        var a = PaycheckPlanService.Allocate(PaycheckPlanService.Paychecks(incomes, Today, new DateOnly(2026, 12, 20)), obligations,
            4000, PaycheckPlanService.IncomeBasisFor(incomes)).Single();

        Assert.Equal(50m, a.Lines.Single().Amount);
    }

    [Fact]
    public void Reserve_here_keeps_what_the_balance_must_hold_and_each_payday_reserves_its_share_without_a_transfer()
    {
        // One checking account (no set-aside account): the house, $2,730.26 on Dec 16, is paid from it. Job lands
        // there on Dec 15; planned income $7,500, so Job's share of the house is 36.4% = $1,365.13 → $1,366.
        Obligation[] obligations = [new(ObligationKind.Debt, 1, "House", 2730.26m, PlanAction.SetAside, new DateOnly(2026, 12, 16), Checking)];
        Income[] incomes = [new() { Id = 1, Name = "Job", EstimatedAmount = 3750, Frequency = IncomeFrequency.SemiMonthly, NextPaymentDate = new(2026, 12, 15), BankAccountId = Checking }];
        var opening = new Dictionary<int, decimal>();

        var moves = PaycheckPlanService.PlanMoves(incomes, obligations, 7500, Today, new DateOnly(2026, 12, 20),
            new Dictionary<int, SetAsideCash> { [Checking] = new(3000, [(new DateOnly(2026, 12, 16), -2730.26m)], IsReserve: true) },
            reserveOpening: opening);

        var dec15 = Assert.Single(moves);
        Assert.True(dec15.IsReserve);
        Assert.Equal(1366m, dec15.Amount);
        Assert.Equal(0m, dec15.CatchUp);
        Assert.Equal(2730.26m - 1366m, opening[Checking]);   // today's balance holds the rest

        // No transfer rows for a reserve: the money doesn't move.
        Assert.Empty(PaycheckPlanService.SetAsideTransfers(9, incomes, obligations, 7500, new Dictionary<int, string>(), Today,
            new DateOnly(2026, 12, 20), new Dictionary<int, SetAsideCash> { [Checking] = new(3000, [(new DateOnly(2026, 12, 16), -2730.26m)], IsReserve: true) }));
    }

    [Fact]
    public void Reserve_here_with_too_little_in_the_account_catches_up_from_the_payday()
    {
        Obligation[] obligations = [new(ObligationKind.Debt, 1, "House", 2730.26m, PlanAction.SetAside, new DateOnly(2026, 12, 16), Checking)];
        Income[] incomes = [new() { Id = 1, Name = "Job", EstimatedAmount = 3750, Frequency = IncomeFrequency.SemiMonthly, NextPaymentDate = new(2026, 12, 15), BankAccountId = Checking }];
        var opening = new Dictionary<int, decimal>();

        var moves = PaycheckPlanService.PlanMoves(incomes, obligations, 7500, Today, new DateOnly(2026, 12, 20),
            new Dictionary<int, SetAsideCash> { [Checking] = new(500, [(new DateOnly(2026, 12, 16), -2730.26m)], IsReserve: true) },
            reserveOpening: opening);

        Assert.Equal(500m, opening[Checking]);                 // all of the balance
        Assert.Equal(2231m, moves.Single().Amount);            // $2,230.26 still needed, rounded up
        Assert.Equal(0m, moves.Single().Uncovered);
    }

    [Fact]
    public void A_paycheck_landing_elsewhere_moves_its_share_into_the_reserve_account()
    {
        Obligation[] obligations = [new(ObligationKind.Debt, 1, "House", 2000, PlanAction.SetAside, new DateOnly(2027, 1, 20), Checking)];
        Income[] incomes =
        [
            new() { Id = 1, Name = "Job", EstimatedAmount = 3000, Frequency = IncomeFrequency.SemiMonthly, NextPaymentDate = new(2026, 12, 15), BankAccountId = Checking },
            new() { Id = 2, Name = "Katie", EstimatedAmount = 1000, Frequency = IncomeFrequency.SemiMonthly, NextPaymentDate = new(2026, 12, 15), BankAccountId = Ally }
        ];
        var cash = new Dictionary<int, SetAsideCash> { [Checking] = new(5000, [(new DateOnly(2027, 1, 20), -2000m)], IsReserve: true) };

        var rows = PaycheckPlanService.SetAsideTransfers(9, incomes, obligations, 8000, new Dictionary<int, string>(), Today,
            new DateOnly(2026, 12, 20), cash);

        // Katie's paycheck (in another account) transfers its $250 share; Job's is reserved in place, no rows.
        Assert.Equal([-250m, 250m], rows.Select(r => r.Amount).ToArray());
        Assert.Equal([Ally, Checking], rows.Select(r => r.BankAccountId).ToArray());
    }
}
