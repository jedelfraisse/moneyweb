using MoneyWeb.Data.Models;
using MoneyWeb.Data.Services;

namespace MoneyWeb.Tests;

public class ExtraPaymentOptionsTests
{
    [Fact]
    public void Fixed_payment_debts_take_no_extra_principal_even_if_flagged()
    {
        var debt = new Debt { IsFixedPayment = true, AcceptedExtraPayments = ExtraPaymentKinds.Principal };

        Assert.False(debt.AcceptsExtraPrincipal);
        Assert.Equal([ExtraPaymentKind.Other], debt.OfferedExtraPaymentKinds());
    }

    [Fact]
    public void Mortgage_with_escrow_offers_principal_escrow_and_other()
    {
        var debt = new Debt { AcceptedExtraPayments = ExtraPaymentKinds.Principal | ExtraPaymentKinds.Escrow };

        Assert.Equal([ExtraPaymentKind.Principal, ExtraPaymentKind.Escrow, ExtraPaymentKind.Other], debt.OfferedExtraPaymentKinds());
    }

    [Fact]
    public void Payoff_plan_sends_extra_money_only_to_debts_that_take_principal_only_payments()
    {
        // Avalanche would target the 25% card first, but it doesn't take principal-only payments.
        var noExtras = new Debt { Id = 1, Name = "No extras", Balance = 1000, InterestRate = 0.25m, MinimumPayment = 50, IsActive = true,
                                  AcceptedExtraPayments = ExtraPaymentKinds.None };
        var takesExtras = new Debt { Id = 2, Name = "Takes extras", Balance = 1000, InterestRate = 0.10m, MinimumPayment = 50, IsActive = true };

        var plan = new DebtPayoffService().Calculate([noExtras, takesExtras], monthlyBudget: 300).Avalanche;

        Assert.Equal(50m, plan.NextPaymentAmounts[noExtras.Id]);
        Assert.Equal(250m, plan.NextPaymentAmounts[takesExtras.Id]);
    }
}
