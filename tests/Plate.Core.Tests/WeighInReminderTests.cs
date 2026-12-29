using FluentAssertions;
using Plate.Core.Reminders;

namespace Plate.Core.Tests;

/// <summary>SPEC 5.15.</summary>
public class WeighInReminderTests
{
    // A Tuesday.
    private static readonly DateOnly Day = new(2026, 12, 29);
    private static readonly TimeOnly At = new(7, 30);

    [Theory]
    [InlineData("07:29", false)]
    [InlineData("07:30", true)]
    [InlineData("09:29", true)]
    [InlineData("09:30", false)]
    [InlineData("23:59", false)]
    public void It_is_due_from_its_time_for_two_hours(string now, bool due) =>
        WeighInReminder.IsDue(At, WeekDays.All, null, Day.ToDateTime(TimeOnly.Parse(now))).Should().Be(due);

    [Fact]
    public void It_comes_once_a_day_and_again_the_next_day()
    {
        var now = Day.ToDateTime(new TimeOnly(7, 31));
        WeighInReminder.IsDue(At, WeekDays.All, Day, now).Should().BeFalse();
        WeighInReminder.IsDue(At, WeekDays.All, Day.AddDays(-1), now).Should().BeTrue();
    }

    [Fact]
    public void It_comes_only_on_the_days_picked()
    {
        for (var i = 0; i < 7; i++)
        {
            var now = Day.AddDays(i).ToDateTime(At);
            WeighInReminder.IsDue(At, WeekDays.Tuesday | WeekDays.Sunday, null, now).Should().Be(now.DayOfWeek is DayOfWeek.Tuesday or DayOfWeek.Sunday);
        }

        WeighInReminder.IsDue(At, WeekDays.None, null, Day.ToDateTime(At)).Should().BeFalse();
    }

    [Fact]
    public void One_late_in_the_evening_is_not_carried_into_the_next_day()
    {
        var late = new TimeOnly(23, 30);
        WeighInReminder.IsDue(late, WeekDays.All, null, Day.ToDateTime(new TimeOnly(23, 59))).Should().BeTrue();
        WeighInReminder.IsDue(late, WeekDays.All, null, Day.AddDays(1).ToDateTime(new TimeOnly(0, 15))).Should().BeFalse();
    }

    [Fact]
    public void Every_day_of_the_week_has_its_own_flag() =>
        Enum.GetValues<DayOfWeek>().Select(WeighInReminder.For).Aggregate((a, b) => a | b).Should().Be(WeekDays.All);
}
