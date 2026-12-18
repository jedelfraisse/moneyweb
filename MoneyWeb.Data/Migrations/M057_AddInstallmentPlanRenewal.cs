using FluentMigrator;

namespace MoneyWeb.Data.Migrations;

/// <summary>Installment plans (DebtType 7): a bill paid in installments that starts over each term, like an insurance
/// premium. RenewalDate is when the next term starts, TermMonths its length, RenewalPremium the expected total for it,
/// and RenewalInstallments how many payments it's split into (null: one a month).</summary>
[Migration(20261217090000)]
public class M057_AddInstallmentPlanRenewal : Migration
{
    public override void Up()
    {
        Alter.Table("Debts")
            .AddColumn("RenewalDate").AsDate().Nullable()
            .AddColumn("TermMonths").AsInt32().Nullable()
            .AddColumn("RenewalPremium").AsDecimal(12, 2).Nullable()
            .AddColumn("RenewalInstallments").AsInt32().Nullable();
    }

    public override void Down()
    {
        Delete.Column("RenewalDate").Column("TermMonths").Column("RenewalPremium").Column("RenewalInstallments").FromTable("Debts");
    }
}
