using FluentMigrator;

namespace MoneyWeb.Data.Migrations;

/// <summary>Debts.PastDueAmount: what the lender says is past due (missed payments and late fees), so it's never
/// forgotten and the catch-up can be estimated. Cleared by the user once they're current.</summary>
[Migration(20261208070000)]
public class M051_AddDebtPastDue : Migration
{
    public override void Up()
    {
        Alter.Table("Debts").AddColumn("PastDueAmount").AsDecimal(12, 2).Nullable();
    }

    public override void Down()
    {
        Delete.Column("PastDueAmount").FromTable("Debts");
    }
}
