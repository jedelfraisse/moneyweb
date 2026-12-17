using FluentMigrator;

namespace MoneyWeb.Data.Migrations;

/// <summary>One-off checks replace the short-lived "One time" income (frequency 5, M055): a bonus or reimbursement is
/// posted as a check from an existing income source (an Income cash-flow entry marked IsExtraPayment), not added as
/// its own income. Any one-time income's pending entry becomes such a check; the income is set inactive (frequency
/// Yearly, so the app can read it). M055's columns go.</summary>
[Migration(20261216150000)]
public class M056_OneOffChecksReplaceOneTimeIncome : Migration
{
    public override void Up()
    {
        Execute.Sql("""
            UPDATE cf SET IsExtraPayment = 1, IsManualOverride = 1, ExtraPaymentKind = NULL,
                          Description = CONCAT('One-off check: ', i.Name), UpdatedAt = GETUTCDATE()
            FROM CashFlowTransactions cf
            INNER JOIN Income i ON i.Id = cf.ReferenceId AND i.UserId = cf.UserId
            WHERE cf.Category = 3 AND cf.IsProjected = 1 AND i.Frequency = 5;
            UPDATE Income SET IsActive = 0, Frequency = 4, UpdatedAt = GETUTCDATE() WHERE Frequency = 5;
            """);
        Delete.Column("ReceivedOn").FromTable("Income");
        Delete.Column("ReceivedAmount").FromTable("Income");
    }

    public override void Down()
    {
        Alter.Table("Income").AddColumn("ReceivedOn").AsDate().Nullable();
        Alter.Table("Income").AddColumn("ReceivedAmount").AsDecimal(18, 2).Nullable();
    }
}
