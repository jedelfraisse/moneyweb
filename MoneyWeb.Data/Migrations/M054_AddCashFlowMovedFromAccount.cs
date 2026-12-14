using FluentMigrator;

namespace MoneyWeb.Data.Migrations;

/// <summary>CashFlowTransactions.MovedFromAccountId / WasManualBeforeMove: one bill or debt payment paid from a different
/// account this time only (e.g. from checking when there's no time to fill the set-aside account), and what to restore
/// when it's moved back.</summary>
[Migration(20261214090000)]
public class M054_AddCashFlowMovedFromAccount : Migration
{
    public override void Up()
    {
        Alter.Table("CashFlowTransactions").AddColumn("MovedFromAccountId").AsInt32().Nullable();
        Alter.Table("CashFlowTransactions").AddColumn("WasManualBeforeMove").AsBoolean().NotNullable().WithDefaultValue(false);
    }

    public override void Down()
    {
        Delete.Column("MovedFromAccountId").FromTable("CashFlowTransactions");
        Delete.DefaultConstraint().OnTable("CashFlowTransactions").OnColumn("WasManualBeforeMove");
        Delete.Column("WasManualBeforeMove").FromTable("CashFlowTransactions");
    }
}
