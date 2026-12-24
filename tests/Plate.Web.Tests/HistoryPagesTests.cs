using System.Net;
using FluentAssertions;
using Plate.Core.Domain;
using Plate.Web.Features.Training;

namespace Plate.Web.Tests;

/// <summary>The history has every workout, a page at a time. It used to stop at the last 200.</summary>
public class HistoryPagesTests(PostgresFixture fixture) : IDisposable, IClassFixture<PostgresFixture>
{
    private static readonly DateTimeOffset Start = new(2025, 1, 1, 8, 0, 0, TimeSpan.Zero);

    private readonly AppFactory app = new(fixture);

    public void Dispose()
    {
        app.Dispose();
        GC.SuppressFinalize(this);
    }

    [Fact]
    public async Task Every_workout_can_be_reached()
    {
        var (client, userId) = await app.SignedInUserAsync();
        await using var s = new UserScope(fixture, userId);
        await using var other = new UserScope(fixture, await fixture.CreateUserAsync());
        async Task<string> PageAsync(string path) => WebUtility.HtmlDecode(await client.GetStringAsync(path));
        await AddWorkoutsAsync(other, 1);
        (await PageAsync("/train/history")).Should().Contain("No workouts yet");

        await AddWorkoutsAsync(s, 205);

        var first = await s.Sessions.HistoryAsync(1, default);
        (first.Total, first.Pages, first.Items.Count).Should().Be((205, 7, SessionService.HistoryPageSize));
        var all = new List<HistoryItem>();
        for (var page = 1; page <= first.Pages; page++)
        {
            all.AddRange((await s.Sessions.HistoryAsync(page, default)).Items);
        }

        all.Should().HaveCount(205).And.OnlyHaveUniqueItems(w => w.Id).And.BeInDescendingOrder(w => w.StartedAt);
        all[^1].StartedAt.Should().Be(Start);
        (await PageAsync("/train/history")).Should().Contain("Page 1 of 7").And.Contain("href=\"/train/history?page=2\"").And.NotContain("rel=\"prev\"");
        (await PageAsync("/train/history?page=2")).Should().Contain("rel=\"prev\" href=\"/train/history\"").And.Contain("href=\"/train/history?page=3\"");
        (await PageAsync("/train/history?page=7")).Should().Contain($"/train/sessions/{all[^1].Id}/summary").And.NotContain("rel=\"next\"");
    }

    [Theory]
    [InlineData(-3, 1)]
    [InlineData(99, 2)]
    public async Task A_page_that_does_not_exist_is_the_closest_one(int asked, int shown)
    {
        await using var s = new UserScope(fixture, await fixture.CreateUserAsync());
        await AddWorkoutsAsync(s, SessionService.HistoryPageSize + 1);
        (await s.Sessions.HistoryAsync(asked, default)).Number.Should().Be(shown);
    }

    private static async Task AddWorkoutsAsync(UserScope s, int count)
    {
        s.Db.Sessions.AddRange(Enumerable.Range(0, count).Select(i =>
            new WorkoutSession { UserId = s.UserId, StartedAt = Start.AddDays(i), EndedAt = Start.AddDays(i).AddHours(1) }));
        await s.Db.SaveChangesAsync();
    }
}
