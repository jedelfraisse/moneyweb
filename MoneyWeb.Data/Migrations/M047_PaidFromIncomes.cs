using FluentMigrator;

namespace MoneyWeb.Data.Migrations;

/// <summary>
/// PaidFromIncomes: which incomes pay a bill, debt or sinking fund in the paycheck plan (any number of them), with an
/// optional fixed percent each for later splits such as a roommate's share. Replaces the single PaidFromIncomeId
/// columns M046 added to Bills and SinkingFunds, carrying their values over.
/// </summary>
[Migration(20261208030000)]
public class M047_PaidFromIncomes : Migration
{
    public override void Up()
    {
        Create.Table("PaidFromIncomes")
            .WithColumn("Id").AsInt32().PrimaryKey().Identity()
            .WithColumn("UserId").AsInt32().NotNullable().ForeignKey("FK_PaidFromIncomes_Users", "Users", "Id")
            .WithColumn("ItemType").AsInt32().NotNullable()
            .WithColumn("ItemId").AsInt32().NotNullable()
            .WithColumn("IncomeId").AsInt32().NotNullable()
            .WithColumn("Percent").AsDecimal(5, 2).Nullable();
        Create.Index("UX_PaidFromIncomes_Item_Income").OnTable("PaidFromIncomes")
            .OnColumn("ItemType").Ascending().OnColumn("ItemId").Ascending().OnColumn("IncomeId").Ascending()
            .WithOptions().Unique();
        Create.Index("IX_PaidFromIncomes_UserId").OnTable("PaidFromIncomes").OnColumn("UserId");

        Execute.Sql("""
            INSERT INTO PaidFromIncomes (UserId, ItemType, ItemId, IncomeId)
            SELECT UserId, 1, Id, PaidFromIncomeId FROM Bills WHERE PaidFromIncomeId IS NOT NULL
            UNION ALL
            SELECT UserId, 3, Id, PaidFromIncomeId FROM SinkingFunds WHERE PaidFromIncomeId IS NOT NULL
            """);
        Delete.Column("PaidFromIncomeId").FromTable("Bills");
        Delete.Column("PaidFromIncomeId").FromTable("SinkingFunds");
    }

    public override void Down()
    {
        Alter.Table("Bills").AddColumn("PaidFromIncomeId").AsInt32().Nullable();
        Alter.Table("SinkingFunds").AddColumn("PaidFromIncomeId").AsInt32().Nullable();
        Execute.Sql("""
            UPDATE b SET PaidFromIncomeId = (SELECT MIN(p.IncomeId) FROM PaidFromIncomes p WHERE p.ItemType = 1 AND p.ItemId = b.Id) FROM Bills b;
            UPDATE f SET PaidFromIncomeId = (SELECT MIN(p.IncomeId) FROM PaidFromIncomes p WHERE p.ItemType = 3 AND p.ItemId = f.Id) FROM SinkingFunds f;
            """);
        Delete.Table("PaidFromIncomes");
    }
}
