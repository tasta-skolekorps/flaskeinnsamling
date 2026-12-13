using Flaskeinnsamling.Api.Rodeark;

namespace Flaskeinnsamling.Tests;

public sealed class CollectionScheduleTests
{
    private static readonly string[] Collections = ["2027-05-19", "2026-10-21", "2027-01-06"];

    [Theory]
    [InlineData("2026-08-01", "2026-10-21")]
    [InlineData("2026-10-21", "2026-10-21")] // collection day itself is still upcoming
    [InlineData("2026-10-22", "2027-01-06")]
    [InlineData("2027-05-19", "2027-05-19")]
    [InlineData("2027-06-30", "2027-05-19")] // all passed: the last one
    public void Upcoming_PicksFirstCollectionOnOrAfterToday(string today, string expected) =>
        Assert.Equal(DateOnly.Parse(expected), CollectionSchedule.Upcoming(Collections, DateOnly.Parse(today)));

    [Fact]
    public void Upcoming_NoCollections_ReturnsNull() =>
        Assert.Null(CollectionSchedule.Upcoming([], new DateOnly(2026, 12, 13)));

    [Fact]
    public void NoticesText_DefaultsToHandoutWeekWednesdayThroughSunday()
    {
        // Monday at least 2 weeks before Wed 2026-10-21 is Mon 2026-10-05.
        Assert.Equal("onsdag 7. oktober, senest søndag 11. oktober",
            CollectionSchedule.NoticesText(new DateOnly(2026, 10, 21), null, null));
    }

    [Fact]
    public void NoticesText_UsesHandoutOverrideAndFixedNoticeDate()
    {
        var handouts = new Dictionary<string, string> { ["2026-10-21"] = "2026-10-12" };
        var notices = new Dictionary<string, string> { ["2027-01-06"] = "2026-12-27" };
        Assert.Equal("onsdag 14. oktober, senest søndag 18. oktober", CollectionSchedule.NoticesText(new DateOnly(2026, 10, 21), handouts, notices));
        Assert.Equal("søndag 27. desember", CollectionSchedule.NoticesText(new DateOnly(2027, 1, 6), handouts, notices));
    }

    [Fact]
    public void Today_UsesOsloTime()
    {
        // 23:30 UTC on 20 October is already 21 October in Oslo (CEST, UTC+2).
        var time = new FixedTime(new DateTimeOffset(2026, 10, 20, 23, 30, 0, TimeSpan.Zero));
        Assert.Equal(new DateOnly(2026, 10, 21), CollectionSchedule.Today(time));
    }

    private sealed class FixedTime(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }
}
