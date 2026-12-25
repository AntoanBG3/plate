using System.Globalization;
using FluentAssertions;
using Plate.Core.Domain;
using Plate.Core.Time;

namespace Plate.E2E.Tests;

/// <summary>Progress charts draw what their legends list (Phase 11) and mount lazily after paint.</summary>
public class ChartTests(E2EFixture app) : IClassFixture<E2EFixture>
{
    [Fact]
    public async Task A_target_with_one_day_so_far_shows_as_a_point()
    {
        await using var phone = await app.SignedInPhoneAsync(E2EFixture.Chromium);
        await phone.WithTargetsAsync(app);
        await phone.GoAsync("/today"); // stores today's estimate, the first day with a target
        // The user's day, as the app has it (the browser's UTC date can be a day off near midnight in Sofia).
        await phone.GoAsync("/food");
        var quick = await phone.Page.Locator("[data-sheet-open='quick-sheet']").First.GetAttributeAsync("hx-get");
        var date = System.Text.RegularExpressions.Regex.Match(quick!, @"date=([0-9-]+)").Groups[1].Value;
        await phone.PostAsync("/food/quick", new() { ["date"] = date, ["meal"] = "Lunch", ["kcal"] = "600", ["protein"] = "40" });
        await phone.GoAsync("/progress");
        await phone.Page.Locator("#calories-chart").ScrollIntoViewIfNeededAsync();
        await phone.Page.WaitForFunctionAsync("() => window.Chart && Chart.getChart(document.getElementById('calories-chart'))");
        await phone.Page.Locator("#protein-chart").ScrollIntoViewIfNeededAsync();
        await phone.Page.WaitForFunctionAsync("() => window.Chart && Chart.getChart(document.getElementById('protein-chart'))");

        var radii = await phone.Page.EvaluateAsync<double[]>("""
            () => ["calories-chart", "protein-chart"].map((id) => {
                const chart = Chart.getChart(document.getElementById(id));
                const meta = chart.getDatasetMeta(1); // Target, Aim
                const last = meta.data[meta.data.length - 1];
                return last.options.radius;
            })
            """);
        radii.Should().AllSatisfy(r => r.Should().BeGreaterThan(0, "a line needs two days; one day is drawn as a point"));
        phone.ShouldHaveNoErrors();
    }

    [Theory]
    [InlineData(E2EFixture.Chromium)]
    [InlineData(E2EFixture.WebKit)]
    public async Task Soft_navigation_to_progress_draws_charts_lazily_and_redraws_on_theme_change(string browser)
    {
        await using var phone = await app.SignedInPhoneAsync(browser);
        await phone.WithTargetsAsync(app);
        var today = UserClock.Today(DateTimeOffset.UtcNow, UserProfile.DefaultTimeZoneId);
        foreach (var (offset, kg) in new[] { (-2, "80.0"), (-1, "80.2"), (0, "80.4") })
        {
            var day = today.AddDays(offset).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            await phone.PostAsync("/progress/measurements", new() { ["date"] = day, ["weightKg"] = kg });
        }

        await phone.PostAsync("/food/quick", new()
        {
            ["date"] = today.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            ["meal"] = "Lunch",
            ["kcal"] = "600",
            ["protein"] = "40",
        });

        // Start on Today so Chart.js and progress.js load through nav.js's data-nav-defer path.
        await phone.GoAsync("/today");
        await phone.NavigateByAsync(() => phone.TapAsync(".tabbar a[href='/progress']"), "/progress");
        await phone.Page.WaitForFunctionAsync("() => window.Chart && Chart.getChart(document.getElementById('weight-chart'))");

        // A chart below the fold is not constructed until scrolled into view.
        (await phone.Page.EvaluateAsync<bool>("() => !!Chart.getChart(document.getElementById('protein-chart'))"))
            .Should().BeFalse("off-screen charts wait until scrolled into view");

        await phone.Page.Locator("#protein-chart").ScrollIntoViewIfNeededAsync();
        await phone.Page.WaitForFunctionAsync("() => window.Chart && Chart.getChart(document.getElementById('protein-chart'))");

        // Switching theme destroys and cleanly rebuilds visible charts without console errors.
        await phone.Page.EvaluateAsync("() => { window.__beforeTheme = Chart.getChart(document.getElementById('protein-chart')); document.documentElement.dataset.theme = 'light'; }");
        await phone.Page.WaitForFunctionAsync("""
            () => {
                const c = Chart.getChart(document.getElementById('protein-chart'));
                return !!c && c !== window.__beforeTheme;
            }
            """);

        phone.ShouldHaveNoErrors();
    }
}
