using FluentMigrator;

namespace MoneyWeb.Data.Migrations;

/// <summary>SinkingFunds.PaidFromAccountId: the account the fund's bill is paid from, when it isn't the account the
/// money is kept in (kept in savings, paid from checking). Cash flow moves the saved money over a few days before the
/// due date. A fund already kept in a savings account is paid from its transfer-from account: savings doesn't pay bills.</summary>
[Migration(20261218120000)]
public class M059_AddSinkingFundPaidFrom : Migration
{
    public override void Up()
    {
        Alter.Table("SinkingFunds").AddColumn("PaidFromAccountId").AsInt32().Nullable();
        Execute.Sql("""
            UPDATE sf SET PaidFromAccountId = sf.FundingAccountId
            FROM SinkingFunds sf
            JOIN BankAccounts kept ON kept.Id = sf.BankAccountId
            WHERE kept.AccountType = 1 AND sf.FundingAccountId IS NOT NULL AND sf.FundingAccountId <> sf.BankAccountId;
            """);
    }

    public override void Down()
    {
        Delete.Column("PaidFromAccountId").FromTable("SinkingFunds");
    }
}
