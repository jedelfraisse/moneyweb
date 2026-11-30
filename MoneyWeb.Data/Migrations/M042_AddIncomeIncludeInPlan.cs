using FluentMigrator;

namespace MoneyWeb.Data.Migrations;

/// <summary>Income.IncludeInPlan: whether the paycheck plan counts on this income (default yes).</summary>
[Migration(20261130020000)]
public class M042_AddIncomeIncludeInPlan : Migration
{
    public override void Up()
    {
        Alter.Table("Income").AddColumn("IncludeInPlan").AsBoolean().NotNullable().WithDefaultValue(true);
    }

    public override void Down()
    {
        Delete.DefaultConstraint().OnTable("Income").OnColumn("IncludeInPlan");
        Delete.Column("IncludeInPlan").FromTable("Income");
    }
}
