using FluentMigrator;

namespace MoneyWeb.Data.Migrations;

/// <summary>
/// Bills charged to a card are paid off from the bank on the card's due date (per card, on by default):
/// - Debts.PayOffChargesMonthly: whether a card's bill charges are paid in full each month.
/// - Bills.CardChargesFrom: first charge date that's on the card, so charges made before the bill was moved to the card
///   (already paid from a bank account) aren't paid twice. Bills already on a card start from today.
/// - Bills.CardPaidThrough: latest card due date whose payoff was cleared or skipped, so it isn't regenerated.
/// </summary>
[Migration(20261130000000)]
public class M040_AddCardChargePayoff : Migration
{
    public override void Up()
    {
        Alter.Table("Debts").AddColumn("PayOffChargesMonthly").AsBoolean().NotNullable().WithDefaultValue(true);
        Alter.Table("Bills").AddColumn("CardChargesFrom").AsDate().Nullable();
        Alter.Table("Bills").AddColumn("CardPaidThrough").AsDate().Nullable();
        Execute.Sql("UPDATE Bills SET CardChargesFrom = CAST(GETDATE() AS date) WHERE DebtId IS NOT NULL;");
    }

    public override void Down()
    {
        Delete.Column("CardPaidThrough").FromTable("Bills");
        Delete.Column("CardChargesFrom").FromTable("Bills");
        Delete.DefaultConstraint().OnTable("Debts").OnColumn("PayOffChargesMonthly");
        Delete.Column("PayOffChargesMonthly").FromTable("Debts");
    }
}
