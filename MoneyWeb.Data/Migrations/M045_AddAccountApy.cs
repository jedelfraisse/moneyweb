using FluentMigrator;

namespace MoneyWeb.Data.Migrations;

/// <summary>BankAccounts.AnnualPercentageYield: the account's APY as a percent (3.20 = 3.20%). Cash flow shows the
/// interest it's expected to earn at the end of each month. Null when the account earns none.</summary>
[Migration(20261208010000)]
public class M045_AddAccountApy : Migration
{
    public override void Up()
    {
        Alter.Table("BankAccounts").AddColumn("AnnualPercentageYield").AsDecimal(6, 3).Nullable();
    }

    public override void Down()
    {
        Delete.Column("AnnualPercentageYield").FromTable("BankAccounts");
    }
}
