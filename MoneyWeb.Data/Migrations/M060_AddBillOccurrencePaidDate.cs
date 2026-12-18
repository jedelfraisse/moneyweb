using FluentMigrator;

namespace MoneyWeb.Data.Migrations;

/// <summary>BillOccurrences.PaidDate and InvoiceNumber: a paid bill's history line is the date it was paid, the amount
/// and, when there is one, the bill's invoice number. Bills already paid get their sent date, else their planned pay
/// date, else their due date.</summary>
[Migration(20261218150000)]
public class M060_AddBillOccurrencePaidDate : Migration
{
    public override void Up()
    {
        Alter.Table("BillOccurrences")
            .AddColumn("PaidDate").AsDate().Nullable()
            .AddColumn("InvoiceNumber").AsString(100).Nullable();
        Execute.Sql("UPDATE BillOccurrences SET PaidDate = COALESCE(SubmittedDate, PlannedPayDate, DueDate) WHERE Status = 3;");
    }

    public override void Down()
    {
        Delete.Column("PaidDate").FromTable("BillOccurrences");
        Delete.Column("InvoiceNumber").FromTable("BillOccurrences");
    }
}
