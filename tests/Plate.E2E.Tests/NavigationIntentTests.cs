using FluentAssertions;
using Microsoft.EntityFrameworkCore;

namespace Plate.E2E.Tests;

public class NavigationIntentTests(E2EFixture app) : IClassFixture<E2EFixture>
{
    private static async Task NavigateNewPageAsync(Phone phone, Func<Task> action)
    {
        // Another request is deliberately held, so wait for this swap rather than for all loading indicators.
        var before = await phone.Page.EvaluateAsync<int>("() => window.__gymPages");
        await action();
        await phone.Page.WaitForFunctionAsync("before => window.__gymPages > before && !document.documentElement.dataset.nav", before,
            new() { Timeout = 10_000 });
    }

    private static Task HoldTrainAsync(Phone phone, string mode = "response") => phone.Page.EvaluateAsync("""
        mode => {
            const original = window.fetch;
            let held = false;
            window.staleFallbacks = 0;
            window.fetch = async (url, options) => {
                const response = await original(url, options);
                if (new URL(url, location.href).pathname !== "/train" || held) return response;
                held = true;
                window.trainHeld = true;
                await new Promise(resolve => { window.releaseTrain = resolve; });
                if (mode === "failure") throw new TypeError("Synthetic late network failure");
                return response;
            };
            window.oldNavDone = window.gymNav("/train", { fallback: () => { window.staleFallbacks++; } });
        }
        """, mode);

    private static async Task ReleaseTrainAsync(Phone phone)
    {
        await phone.Page.EvaluateAsync("() => window.releaseTrain()");
        await phone.Page.EvaluateAsync("() => window.oldNavDone");
        // A stale full-load fallback crosses the browser navigation boundary after go() returns.
        await phone.Page.WaitForTimeoutAsync(150);
        await phone.SettledAsync();
    }

    private static async Task ShouldShowFoodAsync(Phone phone)
    {
        new Uri(phone.Page.Url).AbsolutePath.Should().Be("/food");
        (await phone.Page.Locator("html").GetAttributeAsync("data-tab")).Should().Be("food");
        (await phone.Page.Locator(".tabbar .is-active").GetAttributeAsync("href")).Should().Be("/food");
    }

    [Theory]
    [InlineData("response")]
    [InlineData("failure")]
    public async Task An_obsolete_response_or_failure_cannot_replace_the_latest_choice(string mode)
    {
        await using var phone = await app.SignedInPhoneAsync(E2EFixture.Chromium);
        await phone.GoAsync("/today");
        await HoldTrainAsync(phone, mode);
        await phone.Page.WaitForFunctionAsync("() => window.trainHeld");
        await NavigateNewPageAsync(phone, () => phone.Page.Locator(".tabbar a[href='/food']").TapAsync());
        await ReleaseTrainAsync(phone);
        await ShouldShowFoodAsync(phone);
        (await phone.Page.EvaluateAsync<int>("() => window.staleFallbacks")).Should().Be(0);
        if (mode == "failure")
        {
            // The current intent still uses its fallback once steady() gives up after 45 s.
            await phone.Page.Clock.InstallAsync();
            await phone.Page.EvaluateAsync("""
                () => {
                    window.fetch = () => Promise.reject(new TypeError("Synthetic current failure"));
                    window.currentNavDone = window.gymNav("/train", { fallback: () => { window.staleFallbacks++; } });
                }
                """);
            await phone.Page.Clock.FastForwardAsync(46_000);
            await phone.Page.EvaluateAsync("() => window.currentNavDone");
            (await phone.Page.EvaluateAsync<int>("() => window.staleFallbacks")).Should().Be(1);
        }
    }

    [Fact]
    public async Task Back_supersedes_an_inflight_navigation()
    {
        await using var phone = await app.SignedInPhoneAsync(E2EFixture.Chromium);
        await phone.GoAsync("/today");
        await NavigateNewPageAsync(phone, () => phone.Page.Locator(".tabbar a[href='/food']").TapAsync());
        await HoldTrainAsync(phone);
        await phone.Page.WaitForFunctionAsync("() => window.trainHeld");
        await NavigateNewPageAsync(phone, async () => { await phone.Page.GoBackAsync(); });
        await ReleaseTrainAsync(phone);
        new Uri(phone.Page.Url).AbsolutePath.Should().Be("/today");
        (await phone.Page.Locator("html").GetAttributeAsync("data-tab")).Should().Be("today");
    }

    [Fact]
    public async Task A_late_post_still_saves_but_does_not_replace_a_newer_get()
    {
        await using var phone = await app.SignedInPhoneAsync(E2EFixture.Chromium);
        await phone.GoAsync("/food");
        await phone.Page.Locator("#meal-dinner .fd-add").TapAsync();
        await phone.Page.Locator("#add-sheet-dinner [data-sheet-open='quick-sheet']").TapAsync();
        await phone.Page.Locator("#quick-body input[name=kcal]").FillAsync("650");
        await phone.Page.EvaluateAsync("""
            () => {
                const original = window.fetch;
                window.fetch = async (url, options) => {
                    if (new URL(url, location.href).pathname === "/food/quick" && options?.method === "POST") {
                        window.postHeld = true;
                        await new Promise(resolve => { window.releasePost = resolve; });
                    }
                    return original(url, options);
                };
                const form = document.querySelector("#quick-body form");
                window.postNavDone = window.gymNav(form.action, { init: { method: "POST", body: new URLSearchParams(new FormData(form)) } });
            }
            """);
        await phone.Page.WaitForFunctionAsync("() => window.postHeld");
        await phone.Page.EvaluateAsync("() => window.gymSheet.hide()");
        await NavigateNewPageAsync(phone, () => phone.Page.Locator(".tabbar a[href='/train']").TapAsync());
        await phone.Page.EvaluateAsync("() => window.releasePost()");
        await phone.Page.EvaluateAsync("() => window.postNavDone");
        await phone.SettledAsync();
        new Uri(phone.Page.Url).AbsolutePath.Should().Be("/train");
        await using var db = app.Db.CreateContext(null);
        var userId = await db.Users.Where(u => u.Email == phone.Email).Select(u => u.Id).SingleAsync();
        (await db.FoodLog.IgnoreQueryFilters().CountAsync(x => x.UserId == userId)).Should().Be(1);
    }
}
