using FluentMigrator;

namespace MoneyWeb.Data.Migrations;

/// <summary>BankAccounts.MinimumBalance ("keep at least"): money that doesn't count as available or safe to spend, with
/// a warning before the balance drops under it; BelowMinimumFee: what the bank charges when it does.</summary>
[Migration(20261208050000)]
public class M049_AddAccountMinimumBalance : Migration
{
    public override void Up()
    {
        Alter.Table("BankAccounts").AddColumn("MinimumBalance").AsDecimal(12, 2).Nullable();
        Alter.Table("BankAccounts").AddColumn("BelowMinimumFee").AsDecimal(10, 2).Nullable();
    }

    public override void Down()
    {
        Delete.Column("BelowMinimumFee").FromTable("BankAccounts");
        Delete.Column("MinimumBalance").FromTable("BankAccounts");
    }
}
