using MoneyWeb.Data.Models;

namespace MoneyWeb.Tests;

/// <summary>"On track" means saving at least the fund's normal pace, not just that the worked-out amount fits.</summary>
public class SinkingFundOnTrackTests
{
    private static SinkingFund Annual(decimal saved, int monthsAway) => new()
    {
        Name = "Maintenance fee", TargetAmount = 647m, CurrentSaved = saved, Frequency = SinkingFundFrequency.Annual,
        NextDueDate = DateOnly.FromDateTime(DateTime.Today).AddMonths(monthsAway)
    };

    [Fact]
    public void Nothing_saved_with_a_month_left_is_behind()
    {
        // Worked out, that's $647 this month: enough to cover it, but twelve times its pace.
        Assert.False(Annual(0, 1).IsOnTrack);
    }

    [Fact]
    public void Saving_at_its_pace_is_on_track()
    {
        Assert.True(Annual(0, 12).IsOnTrack);        // about $54 a month for a year
        Assert.True(Annual(600m, 1).IsOnTrack);      // $47 left in a month
        Assert.True(Annual(647m, 1).IsOnTrack);      // saved in full
    }
}
