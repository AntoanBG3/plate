using FluentAssertions;
using Plate.Core.Domain;
using Plate.Core.Time;

namespace Plate.E2E.Tests;

/// <summary>From Progress to the analysis (SPEC 5.13), on a phone in Bulgarian.</summary>
public class AnalysisFlowTests(E2EFixture app) : IClassFixture<E2EFixture>
{
    [Theory]
    [InlineData(E2EFixture.WebKit, 320)]
    [InlineData(E2EFixture.Chromium, 390)]
    public async Task The_analysis_opens_from_Progress_and_fits_the_phone(string browser, int width)
    {
        await using var phone = await app.SignedInPhoneAsync(browser, width);
        await phone.WithTargetsAsync(app, bulgarian: true);
        var userId = await app.UserIdAsync(phone);
        var today = UserClock.Today(DateTimeOffset.UtcNow, UserProfile.DefaultTimeZoneId);
        await using (var db = app.Db.CreateContext(userId))
        {
            var profile = db.Profiles.Single();
            (profile.Goal, profile.TargetRatePercentPerWeek, profile.GoalWeightKg) = (Goal.Cut, 0.5m, 75);
            for (var day = 1; day <= 20; day++)
            {
                var date = today.AddDays(-day);
                if (!db.Bodyweights.Any(w => w.Date == date))
                {
                    db.Bodyweights.Add(new() { UserId = userId, Date = date, WeightKg = 80 + day * 0.05m });
                }
            }

            await db.SaveChangesAsync();
        }

        // The first one is on Today and leads to the analysis; Progress has the first ones too.
        await phone.GoAsync("/today");
        var advice = await phone.Page.GetAttributeAsync("[data-advice]", "data-advice");
        await phone.NavigateByAsync(() => phone.TapAsync("[data-advice]"), "/progress/analysis");
        (await phone.Page.Locator($"[data-recommendation={advice}]").CountAsync()).Should().Be(1);
        await phone.GoAsync("/progress");
        (await phone.Page.Locator("[data-recommendation]").CountAsync()).Should().BeInRange(1, 3);
        await phone.NavigateByAsync(() => phone.TapAsync("main a[href='/progress/analysis']"), "/progress/analysis");
        (await phone.Page.Locator("[data-bmi] .row-value").TextContentAsync()).Should().MatchRegex(@"^\d+\.\d$");
        (await phone.Page.Locator("[data-forecast-date]").IsVisibleAsync()).Should().BeTrue("the weigh-ins go down towards the goal");
        (await phone.Page.Locator("[data-recommendation]").CountAsync()).Should().BeGreaterThan(0);
        // No food is logged, so the calories don't follow the logs yet (SPEC 5.5).
        (await phone.Page.Locator("[data-adaptive-missing]").TextContentAsync()).Should().Contain("дни със записана храна");

        await phone.FitsAsync("/progress/analysis", "main .row");
        await phone.FitsAsync("/today", "main .row");
        (await phone.Page.Locator("[data-adaptive-missing]").TextContentAsync()).Should().Contain("дни със записана храна");
        phone.ShouldHaveNoErrors();
    }
}
