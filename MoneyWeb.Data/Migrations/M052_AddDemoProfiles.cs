using FluentMigrator;

namespace MoneyWeb.Data.Migrations;

/// <summary>Demo profiles (#110): a user row marked IsDemo, owned by the admin who made it (DemoOwnerUserId). It has
/// no real email and can't be signed into; the owning admin opens it from the admin area. Kept out of user lists.</summary>
[Migration(20261208080000)]
public class M052_AddDemoProfiles : Migration
{
    public override void Up()
    {
        Alter.Table("Users").AddColumn("IsDemo").AsBoolean().NotNullable().WithDefaultValue(false);
        Alter.Table("Users").AddColumn("DemoOwnerUserId").AsInt32().Nullable();
    }

    public override void Down()
    {
        Delete.Column("DemoOwnerUserId").FromTable("Users");
        Delete.Column("IsDemo").FromTable("Users");
    }
}
