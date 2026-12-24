using FluentMigrator;

namespace MoneyWeb.Data.Migrations;

/// <summary>MailSettings: where the shared mail package (SharedCode's Delfraisse.Mail) keeps the site's mail setup
/// (the account, its encrypted password, limits, a pause, the bounce check's place), one row per key. And the sign-in
/// email log gets the sent email's Message-Id and, when it bounced, when and why.</summary>
[Migration(20261224060000)]
public class M063_AddSharedMailSettings : Migration
{
    public override void Up()
    {
        Create.Table("MailSettings")
            .WithColumn("Key").AsString(100).NotNullable().PrimaryKey()
            .WithColumn("Value").AsString(int.MaxValue).NotNullable()
            .WithColumn("UpdatedAtUtc").AsDateTime2().NotNullable().WithDefault(SystemMethods.CurrentUTCDateTime);

        Alter.Table("SignInEmailAttempts")
            .AddColumn("MessageId").AsString(255).Nullable()
            .AddColumn("BouncedAtUtc").AsDateTime2().Nullable()
            .AddColumn("BounceReason").AsString(1000).Nullable();
        Create.Index("IX_SignInEmailAttempts_MessageId").OnTable("SignInEmailAttempts").OnColumn("MessageId");
    }

    public override void Down()
    {
        Delete.Index("IX_SignInEmailAttempts_MessageId").OnTable("SignInEmailAttempts");
        Delete.Column("BounceReason").FromTable("SignInEmailAttempts");
        Delete.Column("BouncedAtUtc").FromTable("SignInEmailAttempts");
        Delete.Column("MessageId").FromTable("SignInEmailAttempts");
        Delete.Table("MailSettings");
    }
}
