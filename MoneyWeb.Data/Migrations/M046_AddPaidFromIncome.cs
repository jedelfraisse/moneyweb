using FluentMigrator;

namespace MoneyWeb.Data.Migrations;

/// <summary>
/// (The PaidFromIncomeId columns are replaced by the PaidFromIncomes table in M047.)
/// Which paychecks carry a bill or sinking fund in the paycheck plan (Bills.PaidFromIncomeId,
/// SinkingFunds.PaidFromIncomeId; null = every paycheck, shared by size), and whether a sinking fund is saved in a
/// set-aside account through the payday moves (SinkingFunds.SaveInSetAsideAccount).
/// </summary>
[Migration(20261208020000)]
public class M046_AddPaidFromIncome : Migration
{
    public override void Up()
    {
        Alter.Table("Bills").AddColumn("PaidFromIncomeId").AsInt32().Nullable();
        Alter.Table("SinkingFunds").AddColumn("PaidFromIncomeId").AsInt32().Nullable();
        Alter.Table("SinkingFunds").AddColumn("SaveInSetAsideAccount").AsBoolean().NotNullable().WithDefaultValue(false);
    }

    public override void Down()
    {
        Delete.DefaultConstraint().OnTable("SinkingFunds").OnColumn("SaveInSetAsideAccount");
        Delete.Column("SaveInSetAsideAccount").FromTable("SinkingFunds");
        Delete.Column("PaidFromIncomeId").FromTable("SinkingFunds");
        Delete.Column("PaidFromIncomeId").FromTable("Bills");
    }
}
