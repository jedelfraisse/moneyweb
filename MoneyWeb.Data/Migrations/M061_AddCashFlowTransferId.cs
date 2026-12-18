using FluentMigrator;

namespace MoneyWeb.Data.Migrations;

/// <summary>CashFlowTransactions.TransferId: links the two sides of a transfer between accounts (taken out of one, put
/// into the other, maybe days later while it processes), so they're sent, cleared, skipped and undone together.</summary>
[Migration(20261218170000)]
public class M061_AddCashFlowTransferId : Migration
{
    public override void Up()
    {
        Alter.Table("CashFlowTransactions").AddColumn("TransferId").AsGuid().Nullable();
        Create.Index("IX_CashFlowTransactions_TransferId").OnTable("CashFlowTransactions")
            .OnColumn("UserId").Ascending().OnColumn("TransferId").Ascending();
    }

    public override void Down()
    {
        Delete.Index("IX_CashFlowTransactions_TransferId").OnTable("CashFlowTransactions");
        Delete.Column("TransferId").FromTable("CashFlowTransactions");
    }
}
