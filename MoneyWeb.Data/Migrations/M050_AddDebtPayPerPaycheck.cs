using FluentMigrator;

namespace MoneyWeb.Data.Migrations;

/// <summary>Debts.PerPaycheckAmount and PerPaycheckIncomeId: pay a fixed amount on every paycheck of one income (e.g.
/// $250 each bi-weekly paycheck) instead of the monthly payment. Above the regular payment goes to principal.</summary>
[Migration(20261208060000)]
public class M050_AddDebtPayPerPaycheck : Migration
{
    public override void Up()
    {
        Alter.Table("Debts").AddColumn("PerPaycheckAmount").AsDecimal(12, 2).Nullable();
        Alter.Table("Debts").AddColumn("PerPaycheckIncomeId").AsInt32().Nullable();
    }

    public override void Down()
    {
        Delete.Column("PerPaycheckIncomeId").FromTable("Debts");
        Delete.Column("PerPaycheckAmount").FromTable("Debts");
    }
}
