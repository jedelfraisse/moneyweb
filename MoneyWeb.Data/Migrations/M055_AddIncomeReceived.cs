using FluentMigrator;

namespace MoneyWeb.Data.Migrations;

/// <summary>Income.ReceivedOn / ReceivedAmount: when a one-time income (a bonus that may not come) actually came in, and
/// how much. Until then the plan doesn't count on it; once it's in, the plan can spread it over that month's checks.</summary>
[Migration(20261216090000)]
public class M055_AddIncomeReceived : Migration
{
    public override void Up()
    {
        Alter.Table("Income").AddColumn("ReceivedOn").AsDate().Nullable();
        Alter.Table("Income").AddColumn("ReceivedAmount").AsDecimal(18, 2).Nullable();
    }

    public override void Down()
    {
        Delete.Column("ReceivedOn").FromTable("Income");
        Delete.Column("ReceivedAmount").FromTable("Income");
    }
}
