using FluentMigrator;

namespace MoneyWeb.Data.Migrations;

/// <summary>BankAccounts.SpendingBudget: a checking account's monthly spending money (gas, groceries and the rest), the
/// plan's Spending envelope. Each check fills its share, from the incomes chosen in PaidFromIncomes (ItemType 4,
/// ItemId the account), or every check by size.</summary>
[Migration(20261218090000)]
public class M058_AddAccountSpendingBudget : Migration
{
    public override void Up()
    {
        Alter.Table("BankAccounts").AddColumn("SpendingBudget").AsDecimal(12, 2).Nullable();
    }

    public override void Down()
    {
        Execute.Sql("DELETE FROM PaidFromIncomes WHERE ItemType = 4;");
        Delete.Column("SpendingBudget").FromTable("BankAccounts");
    }
}
