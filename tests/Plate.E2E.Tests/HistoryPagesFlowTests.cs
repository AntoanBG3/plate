using FluentAssertions;
using Plate.Core.Domain;

namespace Plate.E2E.Tests;

/// <summary>Turning the pages of the workout history on a phone.</summary>
public class HistoryPagesFlowTests(E2EFixture app) : IClassFixture<E2EFixture>
{
    [Theory]
    [InlineData(E2EFixture.Chromium)]
    [InlineData(E2EFixture.WebKit)]
    public async Task The_history_is_turned_and_an_old_workout_opened(string browser)
    {
        var (email, password) = await app.App.CreateUserAsync();
        var start = new DateTimeOffset(2026, 1, 1, 8, 0, 0, TimeSpan.Zero);
        await using (var db = app.Db.CreateContext(null))
        {
            var userId = db.Users.Single(u => u.Email == email).Id;
            db.Sessions.AddRange(Enumerable.Range(0, 65).Select(i => new WorkoutSession { UserId = userId, StartedAt = start.AddDays(i), EndedAt = start.AddDays(i).AddMinutes(20) }));
            await db.SaveChangesAsync();
        }

        await using var phone = await app.PhoneAsync(browser, 390);
        await phone.SignInDirectlyAsync(email, password);
        var page = phone.Page;
        await phone.FitsAsync("/train/history?page=2", ".pager .btn");

        await phone.NavigateByAsync(() => page.Locator("[rel=next]").TapAsync());
        (await page.Locator("main .row").CountAsync()).Should().Be(5);

        var oldest = page.Locator("main .row").Last;
        await oldest.Locator("[data-menu-trigger]").TapAsync();
        await phone.NavigateByAsync(() => oldest.Locator("a[href$='/summary']").TapAsync());
        page.Url.Should().EndWith("/summary");
        phone.ShouldHaveNoErrors();
    }
}
