using FluentMigrator;

namespace MoneyWeb.Data.Migrations;

/// <summary>
/// Lets a bill be charged to a credit card or line of credit (a Debt) instead of paid from a bank account — e.g. a
/// subscription auto-drafted to a card for the points. A bill links to one or the other, never both. Card-charged
/// bills add no cash-flow entries of their own: the card's payment is what leaves the bank account.
/// </summary>
[Migration(20261129000000)]
public class M039_AddBillPaymentDebt : Migration
{
    public override void Up()
    {
        Alter.Table("Bills").AddColumn("DebtId").AsInt32().Nullable();
    }

    public override void Down()
    {
        Delete.Column("DebtId").FromTable("Bills");
    }
}
