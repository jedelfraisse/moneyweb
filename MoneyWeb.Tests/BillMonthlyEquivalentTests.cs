using MoneyWeb.Data.Models;

namespace MoneyWeb.Tests;

public class BillMonthlyEquivalentTests
{
    [Theory]
    [InlineData(BillFrequency.Weekly, 10, 43.33)]
    [InlineData(BillFrequency.BiWeekly, 60, 130)]
    [InlineData(BillFrequency.Monthly, 15.99, 15.99)]
    [InlineData(BillFrequency.BiMonthly, 90, 45)]
    [InlineData(BillFrequency.Quarterly, 90, 30)]
    [InlineData(BillFrequency.SemiAnnual, 600, 100)]
    [InlineData(BillFrequency.Annual, 139, 11.58)]
    public void Averages_the_bill_over_a_month(BillFrequency frequency, double amount, double expected)
    {
        var bill = new Bill { Frequency = frequency, Amount = (decimal)amount };

        Assert.Equal((decimal)expected, bill.MonthlyEquivalent);
    }
}
