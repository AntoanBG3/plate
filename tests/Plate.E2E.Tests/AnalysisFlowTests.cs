using FluentAssertions;
using Microsoft.Playwright;
using Plate.Core.Domain;
using Plate.Core.Time;

namespace Plate.E2E.Tests;

/// <summary>From Progress through the analysis, the sample menu and the report for a period (SPEC 14.7 to 14.10), on a phone in Bulgarian.</summary>
public class AnalysisFlowTests(E2EFixture app) : IClassFixture<E2EFixture>
{
    [Theory]
    [InlineData(E2EFixture.Chromium)]
    [InlineData(E2EFixture.WebKit)]
    public async Task The_analysis_leads_to_a_menu_and_the_report_draws_its_charts(string browser)
    {
        await using var phone = await app.SignedInPhoneAsync(browser);
        await phone.WithTargetsAsync(app, bulgarian: true);
        var userId = await app.UserIdAsync(phone);
        var today = UserClock.Today(DateTimeOffset.UtcNow, UserProfile.DefaultTimeZoneId);
        await using (var db = app.Db.CreateContext(userId))
        {
            db.MaintenanceEstimates.Add(new() { UserId = userId, CalculatedOn = today.AddDays(-21), EstimatedTdeeKcal = 2500, TargetKcal = 2300 });
            for (var day = 1; day <= 20; day++)
            {
                var date = today.AddDays(-day);
                if (!db.Bodyweights.Any(w => w.Date == date))
                {
                    db.Bodyweights.Add(new() { UserId = userId, Date = date, WeightKg = 80 + day * 0.05m });
                }

                db.FoodLog.Add(new() { UserId = userId, Date = date, Meal = Meal.Lunch, Description = "Обяд", Grams = 500, Kcal = 2000 + day * 10, ProteinG = 150, CarbsG = 200, FatG = 60 });
            }

            await db.SaveChangesAsync();
        }

        await phone.GoAsync("/progress");
        await phone.NavigateByAsync(() => phone.TapAsync("main a[href='/progress/analysis']"), "/progress/analysis");
        (await phone.Page.Locator("[data-bmi] .row-value").TextContentAsync()).Should().MatchRegex(@"^\d+\.\d$");

        await phone.NavigateByAsync(() => phone.TapAsync("main a[href='/food/menu']"), "/food/menu");
        var foods = phone.Page.Locator("[data-menu-meal] .row-title");
        var first = await foods.AllTextContentsAsync();
        await phone.NavigateByAsync(() => phone.TapAsync("[data-another-menu]"), "/food/menu");
        (await foods.AllTextContentsAsync()).Should().NotEqual(first, "another number gives another menu");
        await phone.NavigateByAsync(() => phone.TapAsync("#without-Meat"), "/food/menu");
        (await phone.Page.Locator("[data-category=Meat]").CountAsync()).Should().Be(0);
        (await phone.Page.IsCheckedAsync("#without-Meat")).Should().BeTrue();

        await phone.GoAsync("/progress");
        await phone.NavigateByAsync(() => phone.TapAsync("main a[href='/progress/report']"), "/progress/report");
        await phone.Page.FillAsync("#from", today.AddDays(-10).ToString("yyyy-MM-dd"));
        await phone.NavigateByAsync(() => phone.TapAsync("main form button[type=submit]"), "/progress/report");
        var points = await phone.Page.EvaluateAsync<int[]>("""
            async () => {
                const ids = ["report-weight-chart", "balance-chart", "macros-chart"];
                const chart = (id) => window.Chart && Chart.getChart(document.getElementById(id));
                for (let i = 0; i < 100 && !ids.every(chart); i++) { await new Promise((done) => setTimeout(done, 100)); }
                return ids.map((id) => chart(id).data.labels.length);
            }
            """);
        points.Should().Equal([11, 11, 11], "every day of the period has its place");
        phone.ShouldHaveNoErrors();
    }

    [Theory]
    [InlineData(E2EFixture.WebKit, 320)]
    [InlineData(E2EFixture.Chromium, 390)]
    public async Task The_new_pages_fit_a_phone(string browser, int width)
    {
        await using var phone = await app.SignedInPhoneAsync(browser, width);
        await phone.WithTargetsAsync(app, bulgarian: true);
        foreach (var path in new[] { "/progress/analysis", "/food/menu", "/progress/report" })
        {
            await phone.FitsAsync(path, "main .row-link, main .btn, main .field-row");
        }

        phone.ShouldHaveNoErrors();
    }
}
