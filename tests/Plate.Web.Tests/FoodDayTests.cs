using System.Net;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Plate.Core.Time;

namespace Plate.Web.Tests;

public class FoodDayTests(AppFixture host) : IClassFixture<AppFixture>
{
    [Fact]
    public async Task Incomplete_days_keep_their_food_but_leave_the_week_and_report()
    {
        var (client, id) = await host.App.SignedInUserAsync();
        var (other, _) = await host.App.SignedInUserAsync();
        var today = UserClock.Today(DateTimeOffset.UtcNow, Plate.Core.Domain.UserProfile.DefaultTimeZoneId);
        var day = today.AddDays(-1);
        await using var s = new UserScope(host.Db, id);
        await s.FoodLog.AddQuickAsync(day, Plate.Core.Domain.Meal.Lunch, "Lunch", 600, 20, 85, 20, null, null, default);
        var page = $"/food?date={day:yyyy-MM-dd}";
        var token = await AppFactory.TokenAsync(client, page);
        (await client.GetStringAsync(page)).Should().Contain("/food/day");
        var save = await AppFactory.PostAsync(client, "/food/day", token, new()
        {
            ["date"] = day.ToString("yyyy-MM-dd"), ["note"] = "Out with friends", ["incomplete"] = "true",
        });
        save.IsSuccessStatusCode.Should().BeTrue();
        (await s.FoodLog.WeekBeforeAsync(today, default)).Should().BeEmpty();
        (await s.FoodLog.DayAsync(day, default)).Totals.Kcal.Should().Be(600);
        (await client.GetStringAsync(page)).Should().Contain("Out with friends");
        (await other.GetStringAsync(page)).Should().NotContain("Out with friends");
        (await client.GetStringAsync("/progress/report?by=Week")).Should().Contain("Out with friends");
        (await AppFactory.PostAsync(client, "/food/day", token, new() { ["date"] = today.AddDays(1).ToString("yyyy-MM-dd") }))
            .StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await AppFactory.PostAsync(client, "/food/day", token, new() { ["date"] = day.ToString("yyyy-MM-dd") }))
            .IsSuccessStatusCode.Should().BeTrue();
        (await s.FoodLog.WeekBeforeAsync(today, default)).Should().ContainSingle();
    }

    [Fact]
    public async Task The_count_switch_saves_both_ways_and_a_note_alone_leaves_the_day_counting()
    {
        var (client, id) = await host.App.SignedInUserAsync();
        var day = UserClock.Today(DateTimeOffset.UtcNow, Plate.Core.Domain.UserProfile.DefaultTimeZoneId).AddDays(-1);
        var page = $"/food?date={day:yyyy-MM-dd}";
        var token = await AppFactory.TokenAsync(client, page);
        await using var db = host.Db.CreateContext(id);
        // What the form sends: the switch's "false" before the hidden "true" while on, the hidden one alone while off.
        async Task<bool> SaveAsync(string note, params string[] incomplete)
        {
            var fields = incomplete.Select(v => new KeyValuePair<string, string>("incomplete", v))
                .Concat([new("date", $"{day:yyyy-MM-dd}"), new("note", note), new("__RequestVerificationToken", token)]);
            (await client.PostAsync("/food/day", new FormUrlEncodedContent(fields))).StatusCode.Should().Be(HttpStatusCode.Redirect);
            return await db.FoodDays.AnyAsync(d => d.Date == day && d.Incomplete);
        }
        async Task<bool> ShownOnAsync() =>
            System.Text.RegularExpressions.Regex.Match(await client.GetStringAsync(page), "<input id=\"day-counts\"[^>]*>").Value.Contains("checked");

        (await ShownOnAsync()).Should().BeTrue();
        (await SaveAsync("Lunch out", "false", "true")).Should().BeFalse();
        (await ShownOnAsync()).Should().BeTrue();
        (await SaveAsync("Lunch out", "true")).Should().BeTrue();
        (await ShownOnAsync()).Should().BeFalse();
        (await SaveAsync("", "false", "true")).Should().BeFalse();
        (await ShownOnAsync()).Should().BeTrue();
    }
}
