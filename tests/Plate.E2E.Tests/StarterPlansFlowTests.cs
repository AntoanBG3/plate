using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Plate.Core.Domain;
using Plate.Core.Training;

namespace Plate.E2E.Tests;

/// <summary>Phase 17: starter plans, first-time weight hint, last workout's note, and the 10-20 weekly sets band.</summary>
public class StarterPlansFlowTests(E2EFixture app) : IClassFixture<E2EFixture>
{
    [Fact]
    public async Task Bulgarian_new_account_picks_suggested_plan_logs_set_and_sees_last_workout_note()
    {
        await using var phone = await app.SignedInPhoneAsync(E2EFixture.Chromium, width: 390);
        await phone.WithTargetsAsync(app, bulgarian: true);

        // Today's empty state offers "Pick a starting plan" above "Create a template".
        await phone.GoAsync("/today");
        var planLink = phone.Page.Locator(".empty-actions a[href='/train/plans']");
        var templateLink = phone.Page.Locator(".empty-actions a[href='/train/templates']");
        (await planLink.TextContentAsync())!.Trim().Should().Be("Избери начален план");
        (await templateLink.TextContentAsync())!.Trim().Should().Be("Създай шаблон");
        var planBox = await Phone.BoxAsync(planLink);
        var templateBox = await Phone.BoxAsync(templateLink);
        planBox.Y.Should().BeLessThan(templateBox.Y);

        // Pick the suggested plan (3-day full body for a 1990 birth year).
        await phone.NavigateByAsync(() => phone.TapAsync(".empty-actions a[href='/train/plans']"), "/train/plans");
        var suggested = phone.Page.Locator($"[data-starter-plan='{StarterPlans.FullBody3Id}'][data-suggested]");
        (await suggested.CountAsync()).Should().Be(1);
        (await suggested.Locator(".chip").TextContentAsync())!.Trim().Should().Be("Предложено за теб");

        await phone.NavigateByAsync(() => suggested.Locator("button[type=submit]").ClickAsync(), "/train");
        var trainText = await phone.Page.Locator("#main").TextContentAsync();
        trainText.Should().Contain("Цяло тяло А").And.Contain("Цяло тяло Б");

        // Start Full body A from Today and see the first-time hint on its first exercise.
        await phone.NavigateByAsync(() => phone.TapAsync(".tabbar a[href='/today']"), "/today");
        var upNext = phone.Page.Locator("[data-up-next]");
        (await upNext.TextContentAsync()).Should().Contain("Цяло тяло А");

        await phone.NavigateByAsync(() => upNext.Locator("button[type=submit]").ClickAsync());
        phone.Page.Url.Should().Contain("/train/sessions/");
        var firstHint = phone.Page.Locator(".exercise").First.Locator("[data-first-time-hint]");
        (await firstHint.TextContentAsync())!.Trim().Should().Be("Първи път: избери тежест, с която в края на серията да можеш да направиш още 2–3 повторения.");

        // Log a working set, save a workout note, and finish.
        var firstRow = phone.Page.Locator(".exercise").First.Locator(".rows.working .set-row").First;
        await phone.LogSetAsync(firstRow, "60", "10");
        await phone.Page.Locator(".exercise").First.Locator(".rows.working .set-row.done").First.WaitForAsync();

        var sessionPath = new Uri(phone.Page.Url).AbsolutePath;
        var noteText = "По-широк хват на лежанката";
        await phone.Page.FillAsync("#notes", noteText);
        await phone.NavigateByAsync(() => phone.Page.ClickAsync($"form[action='{sessionPath}/notes'] button[type=submit]"), sessionPath);
        await phone.GoAsync(new Uri(await phone.PostAsync($"{sessionPath}/finish")).PathAndQuery);

        // Start Full body A again from Train -> shows the note from the finished session under the title.
        await phone.GoAsync("/train");
        await phone.NavigateByAsync(() => phone.Page.Locator(".list .row", new() { HasTextString = "Цяло тяло А" }).Locator("button[type=submit]").ClickAsync());
        var lastNote = phone.Page.Locator("[data-last-workout-note]");
        (await lastNote.TextContentAsync())!.Trim().Should().Be($"Последния път написа: {noteText}");
        phone.ShouldHaveNoErrors();
    }

    [Fact]
    public async Task Plans_page_offers_two_day_at_65_and_fits_320px_without_horizontal_scroll()
    {
        await using var phone = await app.SignedInPhoneAsync(E2EFixture.Chromium, width: 320);
        await using (var db = app.Db.CreateContext(null))
        {
            var userId = await db.Users.Where(u => u.Email == phone.Email).Select(u => u.Id).SingleAsync();
            await db.Profiles.IgnoreQueryFilters().Where(p => p.UserId == userId).ExecuteUpdateAsync(p => p
                .SetProperty(x => x.BirthYear, DateTimeOffset.UtcNow.Year - 65)
                .SetProperty(x => x.Language, Language.Bulgarian));
        }

        await phone.GoAsync("/train/plans");

        (await phone.Page.Locator($"[data-starter-plan='{StarterPlans.FullBody2Id}'][data-suggested]").CountAsync()).Should().Be(1);
        (await phone.Page.Locator($"[data-starter-plan='{StarterPlans.FullBody3Id}'][data-suggested]").CountAsync()).Should().Be(0);

        var overflow = await phone.Page.EvaluateAsync<int>("() => document.documentElement.scrollWidth - window.innerWidth");
        overflow.Should().BeLessThanOrEqualTo(0, "the starter plans page must not scroll horizontally at 320 px");
        phone.ShouldHaveNoErrors();
    }

    [Fact]
    public async Task Progress_volume_chart_renders_the_10_to_20_sets_band_in_both_themes()
    {
        await using var phone = await app.SignedInPhoneAsync(E2EFixture.Chromium, width: 390);
        var template = await phone.CreateTemplateAsync(app, "Upper A", "Bench press");
        var session = await phone.StartSessionAsync(template);
        var row = phone.Page.Locator(".exercise").First.Locator(".rows.working .set-row").First;
        await phone.LogSetAsync(row, "60", "10");
        await phone.Page.Locator(".rows.working .set-row.done").First.WaitForAsync();
        await phone.PostAsync($"/train/sessions/{session}/finish");

        await phone.GoAsync("/progress");
        await phone.Page.Locator("#volume-chart").ScrollIntoViewIfNeededAsync();
        await phone.Page.WaitForFunctionAsync("() => window.Chart && Chart.getChart(document.getElementById('volume-chart'))");
        // Chart.js draws an animated first frame on requestAnimationFrame; let it paint before sampling pixels.
        await phone.Page.EvaluateAsync("() => new Promise(r => requestAnimationFrame(r))");

        (await phone.Page.Locator("[data-volume-band-note]").TextContentAsync())!.Trim()
            .Should().Be("Most growth comes from about 10 to 20 sets a week per muscle; fewer still works, especially when starting out.");

        // Read the RGBA pixel inside the 10..20 sets band (x=12.5, off the x=15 grid line and near the top where no bar sits).
        const string sampleScript = """
            () => {
                const canvas = document.getElementById("volume-chart");
                const chart = Chart.getChart(canvas);
                const x10 = chart.scales.x.getPixelForValue(10);
                const x20 = chart.scales.x.getPixelForValue(20);
                const dpr = chart.currentDevicePixelRatio || window.devicePixelRatio || 1;
                const px = Math.round(chart.scales.x.getPixelForValue(12.5) * dpr);
                const py = Math.round((chart.chartArea.top + 4) * dpr);
                const data = canvas.getContext("2d").getImageData(px, py, 1, 1).data;
                return [x20 - x10, data[0], data[1], data[2], data[3]];
            }
            """;

        var darkBand = await phone.Page.EvaluateAsync<double[]>(sampleScript);
        darkBand[0].Should().BeGreaterThan(20, "the 10 to 20 sets range must span visible width");
        darkBand[4].Should().BeGreaterThan(0, "the 10-20 sets band should be shaded in dark theme");
        darkBand[2].Should().BeGreaterThan(150, "the dark-theme band uses the brighter dark-mode green tint");
        darkBand[2].Should().BeGreaterThan(darkBand[1], "the dark-theme band uses a green tint");

        // Switch to light theme and confirm the observer actually redraws the canvas with the darker light-theme tint.
        await phone.Page.EvaluateAsync("() => { document.documentElement.dataset.theme = 'light'; }");
        await phone.Page.WaitForFunctionAsync("""
            () => {
                const canvas = document.getElementById("volume-chart");
                const chart = window.Chart && Chart.getChart(canvas);
                if (!chart) return false;
                const dpr = chart.currentDevicePixelRatio || window.devicePixelRatio || 1;
                const px = Math.round(chart.scales.x.getPixelForValue(12.5) * dpr);
                const py = Math.round((chart.chartArea.top + 4) * dpr);
                const data = canvas.getContext("2d").getImageData(px, py, 1, 1).data;
                return data[3] > 0 && data[1] < 150;
            }
            """);

        var lightBand = await phone.Page.EvaluateAsync<double[]>(sampleScript);
        lightBand[0].Should().BeGreaterThan(20);
        lightBand[4].Should().BeGreaterThan(0, "the 10-20 sets band should be shaded in light theme");
        lightBand[2].Should().BeLessThan(150, "the light-theme band uses the light-mode green tint");
        lightBand[2].Should().BeGreaterThan(lightBand[1], "the light-theme band uses a green tint");
        phone.ShouldHaveNoErrors();
    }
}
