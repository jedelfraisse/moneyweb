using FluentMigrator;

namespace MoneyWeb.Data.Migrations;

/// <summary>BankAccounts.IsSetAsideAccount: a separate account for big bills. Each paycheck moves its share of the
/// bills paid from this account into it, so that money isn't counted as safe to spend.</summary>
[Migration(20261208000000)]
public class M044_AddSetAsideAccount : Migration
{
    public override void Up()
    {
        Alter.Table("BankAccounts").AddColumn("IsSetAsideAccount").AsBoolean().NotNullable().WithDefaultValue(false);
    }

    public override void Down()
    {
        Delete.DefaultConstraint().OnTable("BankAccounts").OnColumn("IsSetAsideAccount");
        Delete.Column("IsSetAsideAccount").FromTable("BankAccounts");
    }
}
