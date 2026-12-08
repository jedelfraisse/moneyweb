using FluentMigrator;

namespace MoneyWeb.Data.Migrations;

/// <summary>BankAccounts.ReserveBigBillsHere: keep big-bill money in this account but show it as reserved, for users
/// without a separate set-aside account. Each payday reserves the paycheck's share; paying the bill releases it.</summary>
[Migration(20261208040000)]
public class M048_AddReserveBigBillsHere : Migration
{
    public override void Up()
    {
        Alter.Table("BankAccounts").AddColumn("ReserveBigBillsHere").AsBoolean().NotNullable().WithDefaultValue(false);
    }

    public override void Down()
    {
        Delete.DefaultConstraint().OnTable("BankAccounts").OnColumn("ReserveBigBillsHere");
        Delete.Column("ReserveBigBillsHere").FromTable("BankAccounts");
    }
}
