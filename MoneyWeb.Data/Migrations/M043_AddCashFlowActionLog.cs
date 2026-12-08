using FluentMigrator;

namespace MoneyWeb.Data.Migrations;

/// <summary>
/// CashFlowActionLog: one row per cash-flow entry cleared or skipped, with a snapshot of the entry and of everything
/// the action changed (income next pay date, debt last-paid date and balance, bill occurrences, card payoff date), so
/// the action can be undone. Rows are kept 30 days.
/// </summary>
[Migration(20261130030000)]
public class M043_AddCashFlowActionLog : Migration
{
    public override void Up()
    {
        Create.Table("CashFlowActionLog")
            .WithColumn("Id").AsInt32().PrimaryKey().Identity()
            .WithColumn("UserId").AsInt32().NotNullable()
            .WithColumn("BankAccountId").AsInt32().NotNullable()
            .WithColumn("Action").AsInt32().NotNullable()                 // 0 = cleared, 1 = skipped
            .WithColumn("TransactionDate").AsDate().NotNullable()
            .WithColumn("Description").AsString(500).NotNullable()
            .WithColumn("Amount").AsDecimal(18, 2).NotNullable()
            .WithColumn("Snapshot").AsString(int.MaxValue).NotNullable()  // JSON, see CashFlowUndoSnapshot
            .WithColumn("CreatedAt").AsDateTime2().NotNullable().WithDefault(SystemMethods.CurrentUTCDateTime)
            .WithColumn("UndoneAt").AsDateTime2().Nullable();

        Create.Index("IX_CashFlowActionLog_User_Created").OnTable("CashFlowActionLog")
            .OnColumn("UserId").Ascending().OnColumn("CreatedAt").Descending();
    }

    public override void Down()
    {
        Delete.Table("CashFlowActionLog");
    }
}
