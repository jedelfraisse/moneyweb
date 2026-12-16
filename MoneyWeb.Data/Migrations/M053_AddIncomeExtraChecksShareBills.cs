using FluentMigrator;

namespace MoneyWeb.Data.Migrations;

/// <summary>Income.ExtraChecksShareBills: an extra check (a bi-weekly third, a weekly fifth, a yearly bonus) splits that
/// month's bills with the month's other checks like a regular one (default yes). Off keeps it free for debt or savings.</summary>
[Migration(20261209090000)]
public class M053_AddIncomeExtraChecksShareBills : Migration
{
    public override void Up()
    {
        Alter.Table("Income").AddColumn("ExtraChecksShareBills").AsBoolean().NotNullable().WithDefaultValue(true);
    }

    public override void Down()
    {
        Delete.DefaultConstraint().OnTable("Income").OnColumn("ExtraChecksShareBills");
        Delete.Column("ExtraChecksShareBills").FromTable("Income");
    }
}
