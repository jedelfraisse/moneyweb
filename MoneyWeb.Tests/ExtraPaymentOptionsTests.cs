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

public class AvalancheTieBreakTests
{
    [Fact]
    public void A_zero_percent_promo_card_beats_a_zero_percent_debt_for_extra_money()
    {
        var today = DateOnly.FromDateTime(DateTime.Today);
        var collections = new Debt { Id = 1, Name = "0% collections", Balance = 7700, InterestRate = 0m, MinimumPayment = 25, IsActive = true };
        var promoCard = new Debt
        {
            Id = 8, Name = "Promo card", Balance = 1800, InterestRate = 0.2949m, MinimumPayment = 50, IsActive = true,
            PromoInterestRate = 0m, PromoStartDate = today.AddMonths(-3), PromoExpirationDate = today.AddMonths(28)
        };

        var plan = new MoneyWeb.Data.Services.DebtPayoffService().Calculate([collections, promoCard], monthlyBudget: 375).Avalanche;

        Assert.Equal(350m, plan.NextPaymentAmounts[promoCard.Id]);
        Assert.Equal(25m, plan.NextPaymentAmounts[collections.Id]);
    }
}
