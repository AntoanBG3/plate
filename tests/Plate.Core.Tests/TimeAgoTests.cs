using FluentAssertions;
using Plate.Core.Time;

namespace Plate.Core.Tests;

public class TimeAgoTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 29, 14, 30, 0, TimeSpan.FromHours(2));

    [Theory]
    [InlineData("2026-12-29T14:30:20+02:00", "just now")] // a clock slightly ahead
    [InlineData("2026-12-29T14:29:01+02:00", "just now")]
    [InlineData("2026-12-29T14:29:00+02:00", "1 min ago")]
    [InlineData("2026-12-29T13:30:01+02:00", "59 min ago")]
    [InlineData("2026-12-29T13:30:00+02:00", "1 h ago")]
    [InlineData("2026-12-28T14:30:01+02:00", "23 h ago")]
    [InlineData("2026-12-28T14:30:00+02:00", "yesterday")]
    [InlineData("2026-12-28T00:00:00+02:00", "yesterday")]
    [InlineData("2026-12-27T23:59:00+02:00", "2 days ago")]
    [InlineData("2026-12-23T00:00:00+02:00", "6 days ago")]
    [InlineData("2026-12-22T23:59:00+02:00", "22 Dec")]
    [InlineData("2026-01-01T00:00:00+02:00", "1 Jan")]
    [InlineData("2025-12-31T23:59:00+02:00", "31 Dec 2025")]
    public void Says_how_long_ago_it_was(string at, string text) => TimeAgo.Text(DateTimeOffset.Parse(at), Now).Should().Be(text);
}
