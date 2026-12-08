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
            new() { Id = 2, Name = "Bi-weekly", EstimatedAmount = 1000, Frequency = IncomeFrequency.BiWeekly, NextPaymentDate = new(2027, 1, 1), BankAccountId = Checking }
        ];

        var rows = PaycheckPlanService.SetAsideTransfers(9, incomes, obligations, PaycheckPlanService.PlannedMonthlyIncome(incomes),
            new Dictionary<int, string>(), Today, new DateOnly(2027, 1, 31));

        Assert.DoesNotContain(rows, r => r.ReferenceId == 1);
        Assert.Equal([new DateOnly(2027, 1, 1), new DateOnly(2027, 1, 15)],
            rows.Where(r => r.Amount < 0).Select(r => r.TransactionDate).ToArray());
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
}
