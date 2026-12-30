using FluentAssertions;
using Plate.Core.Admin;
using Plate.Core.Text;

namespace Plate.Core.Tests.Admin;

public class AiSpendingTests
{
    private static AiSpend Call(string day, decimal cost, string task = "parser", string? model = "some/model", bool failed = false) =>
        new(DateOnly.Parse(day), task, model, cost, failed);

    [Fact]
    public void A_month_under_way_is_compared_with_last_month_up_to_the_same_day()
    {
        var spending = AiSpending.Of([Call("2026-12-01", 1), Call("2026-12-10", 2), Call("2026-11-01", 10), Call("2026-11-10", 20), Call("2026-11-11", 40), Call("2026-10-31", 80), Call("2026-12-11", 160)],
            new DateOnly(2026, 12, 10));

        spending.Month.Should().Be(new DateOnly(2026, 12, 1));
        spending.MonthBefore.Should().Be(new DateOnly(2026, 11, 1));
        (spending.Cost, spending.CostBeforeByNow, spending.CostBefore).Should().Be((3, 30, 70), "October and tomorrow don't count");
    }

    [Theory]
    [InlineData("2027-01-31", "2026-12-31", "2026-12-01")]
    [InlineData("2027-03-31", "2027-02-28", "2027-02-01")]
    public void The_last_day_of_a_month_has_all_of_a_shorter_one_before_it(string today, string lastDay, string from)
    {
        AiSpending.From(DateOnly.Parse(today)).Should().Be(DateOnly.Parse(from));
        AiSpending.Of([Call(lastDay, 5)], DateOnly.Parse(today)).CostBeforeByNow.Should().Be(5);
    }

    [Fact]
    public void Each_task_and_model_has_a_line_the_dearest_first()
    {
        var spending = AiSpending.Of(
        [
            Call("2026-12-01", 0.1m, "matcher", "some/decider-20261111"), Call("2026-12-02", 0.2m, "matcher", "some/decider"), Call("2026-12-02", 0, "matcher", null, failed: true),
            Call("2026-12-02", 0.5m), Call("2026-11-02", 4, "weekly", "old/model"),
        ], new DateOnly(2026, 12, 10));

        spending.ByTask.Should().Equal(new AiSpendLine("parser", 1, 0, 0.5m, 0), new AiSpendLine("matcher", 3, 1, 0.3m, 0), new AiSpendLine("weekly", 0, 0, 0, 4));
        spending.ByModel.Should().Equal(new AiSpendLine("some/model", 1, 0, 0.5m, 0), new AiSpendLine("some/decider", 2, 0, 0.3m, 0), new AiSpendLine("old/model", 0, 0, 0, 4),
            new AiSpendLine(AiSpending.UnknownModel, 1, 1, 0, 0));
    }

    [Theory]
    [InlineData("google/gemini-decision-2-20261215", "google/gemini-decision-2")]
    [InlineData("google/gemini-decision-2", "google/gemini-decision-2")]
    [InlineData("some/model-2026121", "some/model-2026121")]
    [InlineData("-20261215", "-20261215")]
    [InlineData("", "")]
    public void The_date_of_a_models_version_is_left_out(string id, string name) => ModelId.WithoutDate(id).Should().Be(name);
}

public class AppUseTests
{
    private static readonly DateOnly Today = new(2026, 12, 30);

    [Fact]
    public void Weeks_are_seven_days_that_end_today()
    {
        var weeks = AppUse.Weeks(
        [
            new("a", Today, UseKind.Meal), new("a", Today, UseKind.Meal), new("a", Today.AddDays(-6), UseKind.Workout), new("b", Today.AddDays(-6), UseKind.WeighIn),
            new("a", Today.AddDays(-7), UseKind.Meal), new("a", Today.AddDays(-14), UseKind.Meal), new("a", Today.AddDays(1), UseKind.Meal),
        ], Today, 2);

        weeks.Should().Equal(new UseWeek(new(2026, 12, 24), Today, 2, 2, 1), new UseWeek(new(2026, 12, 17), new(2026, 12, 23), 1, 1, 0));
    }

    [Fact]
    public void A_week_without_anything_is_there_with_zeros() =>
        AppUse.Weeks([], Today, 1).Should().Equal(new UseWeek(new(2026, 12, 24), Today, 0, 0, 0));
}
