using FluentMigrator;

namespace MoneyWeb.Data.Migrations;

/// <summary>
/// How bills and debts can be paid, and what extra debt payments go toward:
/// - Bills/Debts.PaymentFlexibility: 0 = full amount on the due date (default), 1 = accepts partial payments early.
/// - Debts.AcceptedExtraPayments: flags, 1 = principal only, 2 = escrow. Fixed-payment debts accept none; mortgages
///   also accept escrow.
/// - CashFlowTransactions.ExtraPaymentKind: 1 = principal, 2 = escrow, 3 = other. Existing extra payments are principal.
/// </summary>
[Migration(20261130010000)]
public class M041_AddPaymentOptions : Migration
{
    public override void Up()
    {
        Alter.Table("Bills").AddColumn("PaymentFlexibility").AsInt32().NotNullable().WithDefaultValue(0);
        Alter.Table("Debts").AddColumn("PaymentFlexibility").AsInt32().NotNullable().WithDefaultValue(0);
        Alter.Table("Debts").AddColumn("AcceptedExtraPayments").AsInt32().NotNullable().WithDefaultValue(1);
        Alter.Table("CashFlowTransactions").AddColumn("ExtraPaymentKind").AsInt32().Nullable();

        // DebtType 2 = Mortgage.
        Execute.Sql("""
            UPDATE Debts SET AcceptedExtraPayments = 0 WHERE IsFixedPayment = 1;
            UPDATE Debts SET AcceptedExtraPayments = AcceptedExtraPayments | 2 WHERE DebtType = 2;
            UPDATE CashFlowTransactions SET ExtraPaymentKind = 1 WHERE IsExtraPayment = 1;
            """);
    }

    public override void Down()
    {
        Delete.Column("ExtraPaymentKind").FromTable("CashFlowTransactions");
        Delete.DefaultConstraint().OnTable("Debts").OnColumn("AcceptedExtraPayments");
        Delete.Column("AcceptedExtraPayments").FromTable("Debts");
        Delete.DefaultConstraint().OnTable("Debts").OnColumn("PaymentFlexibility");
        Delete.Column("PaymentFlexibility").FromTable("Debts");
        Delete.DefaultConstraint().OnTable("Bills").OnColumn("PaymentFlexibility");
        Delete.Column("PaymentFlexibility").FromTable("Bills");
    }
}
