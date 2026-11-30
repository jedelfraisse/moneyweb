using FluentMigrator;

namespace MoneyWeb.Data.Migrations;

/// <summary>
/// Marks a scheduled debt payment as extra: made on top of the regular monthly payment (an early payment, extra
/// principal, a late fee). Regenerating the debt's schedule keeps the monthly payment beside it instead of treating
/// it as that period's payment, and clearing it doesn't move the debt's next due date.
/// </summary>
[Migration(20261113000000)]
public class M038_AddExtraDebtPayments : Migration
{
    public override void Up()
    {
        Alter.Table("CashFlowTransactions").AddColumn("IsExtraPayment").AsBoolean().NotNullable().WithDefaultValue(false);
    }

    public override void Down()
    {
        Delete.DefaultConstraint().OnTable("CashFlowTransactions").OnColumn("IsExtraPayment");
        Delete.Column("IsExtraPayment").FromTable("CashFlowTransactions");
    }
}
