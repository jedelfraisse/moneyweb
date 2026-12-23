using FluentMigrator;

namespace MoneyWeb.Data.Migrations;

/// <summary>SignInEmailAttempts: the last 100 sign-in code requests (email entered, IP, browser, result, mail
/// server reply; never the code), so a blocked mailbox can be traced back to what was sent just before.</summary>
[Migration(20261223060000)]
public class M062_AddSignInEmailAttempts : Migration
{
    public override void Up()
    {
        Create.Table("SignInEmailAttempts")
            .WithColumn("Id").AsInt64().PrimaryKey().Identity()
            .WithColumn("AttemptedAtUtc").AsDateTime2().NotNullable().WithDefault(SystemMethods.CurrentUTCDateTime)
            .WithColumn("Email").AsString(256).NotNullable()
            .WithColumn("ClientIp").AsString(64).Nullable()
            .WithColumn("UserAgent").AsString(400).Nullable()
            .WithColumn("Host").AsString(200).Nullable()
            .WithColumn("Outcome").AsString(30).NotNullable()
            .WithColumn("SmtpAccount").AsString(256).Nullable()
            .WithColumn("Error").AsString(2000).Nullable()
            .WithColumn("DurationMs").AsInt32().Nullable();
    }

    public override void Down()
    {
        Delete.Table("SignInEmailAttempts");
    }
}
