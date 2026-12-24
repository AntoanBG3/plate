using FluentAssertions;
using Microsoft.Playwright;
using Plate.Core.Domain;
using Plate.Core.Time;

namespace Plate.E2E.Tests;

/// <summary>The sample menu and the report for a period (SPEC 14.9 and 14.10), on a phone in Bulgarian.</summary>
public class MenuAndReportFlowTests(E2EFixture app) : IClassFixture<E2EFixture>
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
        await phone.NavigateByAsync(() => phone.TapAsync("main a[href='/food/menu']"), "/food/menu");
        var foods = phone.Page.Locator("[data-menu-meal] .row-title");
        var first = await foods.AllTextContentsAsync();
        await phone.NavigateByAsync(() => phone.TapAsync("[data-another-menu]"), "/food/menu");
        (await foods.AllTextContentsAsync()).Should().NotEqual(first, "another number gives another menu");
        await phone.NavigateByAsync(() => phone.TapAsync("#without-Meat"), "/food/menu");
        (await phone.Page.Locator("[data-category=Meat]").CountAsync()).Should().Be(0);
        (await phone.Page.IsCheckedAsync("#without-Meat")).Should().BeTrue();

        await phone.GoAsync("/progress");
        // The balance by day and the share of the macros of the last four weeks, drawn from what is in the page.
        await phone.Page.WaitForFunctionAsync("() => window.Chart && Chart.getChart('balance-chart')?.data.labels.length === 28 && Chart.getChart('shares-chart')?.data.labels.length === 3");
        await phone.NavigateByAsync(() => phone.TapAsync("main a[href='/progress/report']"), "/progress/report");
        // The page stays: the controls change the report under them, and the charts take their data from the JSON address.
        await phone.Page.EvaluateAsync("() => { document.querySelector('.period').dataset.same = 'yes'; }");
        (await ChartsAsync(phone, () => phone.Page.FillAsync("#from", today.AddDays(-10).ToString("yyyy-MM-dd"))))
            .Should().Equal([11, 11, 11, 11, 3], "every day of the period has its place, and the pie has three parts");
        var weeks = await ChartsAsync(phone, () => phone.TapAsync("[data-grouping] label:has([value=Week])"));
        weeks[0].Should().Be(11, "the weight stays by day");
        weeks[1..4].Should().OnlyContain(n => n == 2 || n == 3, "11 days are in two or three weeks").And.AllBeEquivalentTo(weeks[1]);
        (await phone.Page.Locator("[data-groups] tbody tr").CountAsync()).Should().Be(weeks[1]);
        await ChartsAsync(phone, () => phone.Page.SelectOptionAsync("#muscle", "Chest"));
        phone.Page.Url.Should().Contain("by=Week").And.Contain("muscle=Chest");
        (await phone.Page.GetAttributeAsync(".period", "data-same")).Should().Be("yes");
        phone.ShouldHaveNoErrors();
    }

    /// <summary>Changes the report and waits for the charts of the new one: how many places each has.</summary>
    private static async Task<int[]> ChartsAsync(Phone phone, Func<Task> change)
    {
        await phone.Page.EvaluateAsync("() => { document.getElementById('report').dataset.old = 'yes'; }");
        await change();
        await phone.Page.WaitForSelectorAsync("#report:not([data-old])");
        return await phone.Page.EvaluateAsync<int[]>("""
            async () => {
                const ids = ["report-weight-chart", "balance-chart", "target-chart", "macros-chart", "shares-chart"];
                const chart = (id) => window.Chart && Chart.getChart(document.getElementById(id));
                for (let i = 0; i < 100 && !ids.every(chart); i++) { await new Promise((done) => setTimeout(done, 100)); }
                return ids.map((id) => chart(id).data.labels.length);
            }
            """);
    }

    [Theory]
    [InlineData(E2EFixture.WebKit, 320)]
    [InlineData(E2EFixture.Chromium, 390)]
    public async Task The_new_pages_fit_a_phone(string browser, int width)
    {
        await using var phone = await app.SignedInPhoneAsync(browser, width);
        await phone.WithTargetsAsync(app, bulgarian: true);
        foreach (var path in new[] { "/food/menu", "/progress/report" })
        {
            await phone.FitsAsync(path, "main .row-link, main .btn, main .field-row");
        }

        phone.ShouldHaveNoErrors();
    }
}
