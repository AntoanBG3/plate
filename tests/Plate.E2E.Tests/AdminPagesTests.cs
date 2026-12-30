using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Playwright;
using Plate.Core.Domain;
using Plate.Web.Data;
using Plate.Web.Integrations;

namespace Plate.E2E.Tests;

/// <summary>The admin area's places on a phone and on a wide screen (SPEC 12).</summary>
public class AdminPagesTests(E2EFixture app) : IClassFixture<E2EFixture>
{
    private async Task<Phone> UnlockedAsync(string browser, int width)
    {
        var phone = await AdminUnlockFlowTests.DevAsync(app, browser, width, () => { });
        await using (var db = app.Db.CreateContext(null))
        {
            if (!await db.Feedback.IgnoreQueryFilters().AnyAsync())
            {
                var reporter = await db.Users.Select(u => u.Id).FirstAsync();
                db.Feedback.AddRange(Enumerable.Range(1, 40).Select(i => new Feedback
                {
                    ClientId = Guid.NewGuid(), UserId = reporter, CreatedAt = DateTimeOffset.UtcNow.AddHours(-i), Status = FeedbackStatus.Seen, Area = FeedbackArea.CaloriesAndMaintenance,
                    Message = $"Report {i}: the calories on Today don't match the ones on Food after I change the portion of a saved meal",
                }));
                db.Changelog.Add(new ChangelogEntry { CreatedAt = DateTimeOffset.UtcNow, TextEn = "Copy a meal from any day.", TextBg = "Копирай хранене от всеки ден." });
                db.ErrorEvents.Add(new ErrorEvent
                {
                    Fingerprint = "e2e", Type = "InvalidOperationException", Message = "Sequence contains no elements in a source that has a rather long name", Path = "/food/entries/12", Count = 6,
                    Stack = "at Plate.Web.Features.Food.FoodService.OneAsync(Int32 id, CancellationToken ct) in /src/Plate.Web/Features/Food/FoodService.cs:line 120",
                    FirstSeenAt = DateTimeOffset.UtcNow.AddDays(-9), LastSeenAt = DateTimeOffset.UtcNow.AddDays(-8), FirstVersion = "aea2209", LastVersion = "aea2209",
                });
                var guest = (await app.App.CreateUserAsync()).Email;
                var guestId = await db.Users.Where(u => u.Email == guest).Select(u => u.Id).SingleAsync();
                db.ParseRuns.Add(new ParseRun
                {
                    UserId = guestId, CreatedAt = DateTimeOffset.UtcNow, ConfirmedAt = DateTimeOffset.UtcNow, Text = "200 г пилешко филе с ориз и салата", AiModel = "somebody/a-model-with-a-rather-long-name-2026", ParserMs = 900,
                    Corrections = Plate.Core.Nutrition.ParseCorrection.MatchChanged, Parsed = "[]",
                    Resolved = """[{"description":"Пилешко филе","grams":200,"per100":{"kcal":120,"protein":22.5,"carbs":0,"fat":2.6},"foodItemId":1,"matchedName":"Chicken, broilers or fryers, breast, meat only, raw","confidence":"High","notes":[]}]""",
                    Saved = """[{"included":true,"description":"Пилешко филе","grams":180,"per100":{"kcal":165,"protein":31,"carbs":0,"fat":3.6},"foodItemId":2,"corrections":"MatchChanged"}]""",
                });
                db.LabelScans.Add(new LabelScan
                {
                    UserId = guestId, CreatedAt = DateTimeOffset.UtcNow, Model = "somebody/a-model-with-a-rather-long-name-2026", LatencyMs = 1900, Edited = true, Reading = """{"energy_kcal":62}""",
                    Values = """{"kcal":62,"protein":3.4,"carbs":4.7,"fat":3.2,"converted":0,"notes":[],"warnings":[]}""", Saved = """{"kcalPer100g":64,"proteinPer100g":3.4,"carbsPer100g":4.7,"fatPer100g":3.2}""",
                });
                db.FoodItems.Add(new FoodItem { Name = "Айран от село", Source = FoodSource.Manual, KcalPer100g = 38, Brand = "Марица" });
                await db.SaveChangesAsync();
            }
        }

        await phone.GoAsync("/admin/unlock");
        await phone.Page.WaitForURLAsync(url => new Uri(url).AbsolutePath == "/admin");
        return phone;
    }

    [Theory]
    [InlineData(E2EFixture.Chromium, 320)]
    [InlineData(E2EFixture.WebKit, 390)]
    [InlineData(E2EFixture.Chromium, 768)]
    [InlineData(E2EFixture.WebKit, 1024)]
    [InlineData(E2EFixture.Chromium, 1280)]
    public async Task No_page_runs_off_the_side_and_the_tabs_stay_on_one_line(string browser, int width)
    {
        await using var phone = await UnlockedAsync(browser, width);
        foreach (var path in new[] { "/admin", "/admin/food", "/admin/parses", "/admin/swaps", "/admin/labels", "/admin/people", "/admin/ai", "/admin/system" })
        {
            await phone.FitsAsync(path, "main .mode-tab, main .row-link");
            await ListLineTests.CheckAsync(phone, path);
            (await phone.Page.EvaluateAsync<int>("() => new Set(Array.from(document.querySelectorAll('.admin > .mode-tabs .mode-tab'), (t) => Math.round(t.getBoundingClientRect().top))).size"))
                .Should().Be(1, $"the five tabs of {path} are on one line at {width} px");
        }

        int parse, scan, food;
        string person;
        await using (var db = app.Db.CreateContext(null))
        {
            (parse, scan) = (await db.ParseRuns.IgnoreQueryFilters().MaxAsync(r => r.Id), await db.LabelScans.IgnoreQueryFilters().MaxAsync(s => s.Id));
            food = await db.FoodItems.Where(f => f.Source == FoodSource.Manual).MaxAsync(f => f.Id);
            person = (await db.LabelScans.IgnoreQueryFilters().FirstAsync(s => s.Id == scan)).UserId;
        }

        foreach (var path in new[] { "/admin/feedback/1", "/admin/errors/1", $"/admin/parses/{parse}", $"/admin/labels/{scan}", "/admin/swaps/1/2", $"/admin/foods/{food}", $"/admin/users/{person}", "/admin/invites", "/admin/ai/eval", "/admin/ai/model/parser", "/admin/ai/spending", "/admin/ai/key", "/admin/usage", "/admin/services", "/admin/changelog", "/admin/audit" })
        {
            await phone.FitsAsync(path, ".topbar-back, main .admin-opened .btn");
            await ListLineTests.CheckAsync(phone, path);
        }

        phone.ShouldHaveNoErrors();
    }

    [Theory]
    [InlineData(E2EFixture.Chromium)]
    [InlineData(E2EFixture.WebKit)]
    public async Task A_tick_or_a_role_leaves_its_row_as_high_as_the_others(string browser)
    {
        await using var phone = await UnlockedAsync(browser, 390);
        const string model = "meta/muse-ember";
        var cache = app.App.Services.GetRequiredService<IMemoryCache>();
        cache.Set("openrouter-models", (IReadOnlyList<OpenRouterModel>)[new(model, "Meta", "Muse Ember", 0.1m, 0.4m, false, "minimal", false, null, DateTimeOffset.UtcNow.AddDays(-30), null, ["high", "medium", "low", "minimal"])]);
        try
        {
            await using (var scope = app.App.Services.CreateAsyncScope())
            {
                var settings = scope.ServiceProvider.GetRequiredService<OpenRouterSettings>();
                await settings.SetModelAsync(AiTask.Parser, model, default);
                await settings.SetEffortAsync(AiTask.Parser, "low", default);
            }

            await phone.GoAsync("/admin/ai/model/parser");
            await phone.TapAsync("#effort > summary");
            await phone.Page.Locator("#effort .admin-picked").WaitForAsync();
            await phone.AnimationsDoneAsync("#effort > summary");
            var heights = await phone.Page.EvaluateAsync<double[]>("() => [...document.querySelectorAll('#effort > :is(summary, form)')].map((e) => e.getBoundingClientRect().height)");
            heights.Should().HaveCount(6);
            (heights.Max() - heights.Min()).Should().BeLessThan(0.5, "the picked effort's row is as high as the others");
            var (arrow, tick) = (await Phone.BoxAsync(phone.Page.Locator("#effort > summary .row-chevron")), await Phone.BoxAsync(phone.Page.Locator("#effort .admin-picked .icon")));
            (tick.X + tick.Width / 2).Should().BeApproximately(arrow.X + arrow.Width / 2, 0.5f, "the tick is under the arrow");
            var gaps = await phone.Page.EvaluateAsync<double[]>("""
                () => {
                    const list = document.querySelector("#effort").getBoundingClientRect();
                    return [...document.querySelectorAll("#effort > :not(summary)")].flatMap((row) => {
                        const at = row.getBoundingClientRect(), line = getComputedStyle(row, "::before");
                        return line.content === "none" ? [99] : [at.left + parseFloat(line.left) - list.left, list.right - at.right + parseFloat(line.right)];
                    });
                }
                """);
            gaps.Should().HaveCount(12).And.OnlyContain(g => Math.Abs(g) < 0.5, "the lines between the efforts reach both edges of the card");
        }
        finally
        {
            cache.Remove("openrouter-models");
            await using var db = app.Db.CreateContext(null);
            await db.AppSettings.Where(s => s.Name == AiTasks.SettingName(AiTask.Parser) || s.Name == AiTasks.EffortSettingName(AiTask.Parser)).ExecuteDeleteAsync();
        }

        // The account with the Dev role has a label beside its name.
        await phone.GoAsync("/admin/people");
        var people = await phone.Page.EvaluateAsync<double[]>("() => [...document.querySelectorAll('.list > .row')].filter((e) => e.querySelector('.row-title')).map((e) => e.getBoundingClientRect().height)");
        people.Should().HaveCountGreaterThan(1);
        (people.Max() - people.Min()).Should().BeLessThan(0.5, "a role doesn't make its row higher");

        // So has an exercise of one's own, in the list everybody uses.
        await phone.PostAsync("/settings/exercises", new() { ["name"] = "Landmine press", ["primaryMuscle"] = "Shoulders", ["equipment"] = "Barbell" });
        await phone.GoAsync("/train/exercises");
        (await Phone.BoxAsync(phone.Page.Locator(".row", new() { HasText = "Landmine press" }))).Height.Should().BeApproximately(44, 0.5f, "a one-line row is 44 px");
        phone.ShouldHaveNoErrors();
    }

    [Theory]
    [InlineData(E2EFixture.Chromium)]
    [InlineData(E2EFixture.WebKit)]
    public async Task On_a_wide_screen_a_report_opens_beside_the_list_which_stays_where_it_was(string browser)
    {
        await using var phone = await UnlockedAsync(browser, 1280);
        var list = phone.Page.Locator(".admin-list");
        (await phone.Page.Locator(".admin-none").IsVisibleAsync()).Should().BeTrue();
        var row = list.Locator("a.feedback-item", new() { HasText = "Report 12:" });
        await row.ScrollIntoViewIfNeededAsync();
        var scrolled = await list.EvaluateAsync<double>("el => el.scrollTop");
        scrolled.Should().BeGreaterThan(200);
        await phone.NavigateByAsync(() => row.EvaluateAsync("el => el.click()"));

        (await phone.Page.Locator(".admin-opened h1").InnerTextAsync()).Should().Be("Calories and maintenance");
        (await phone.Page.Locator(".admin-opened .admin-text").First.InnerTextAsync()).Should().StartWith("Report 12:");
        (await list.Locator(".is-open").InnerTextAsync()).Should().Contain("Report 12:");
        (await list.EvaluateAsync<double>("el => el.scrollTop")).Should().BeApproximately(scrolled, 1);
        var (left, right) = (await Phone.BoxAsync(list), await Phone.BoxAsync(phone.Page.Locator(".admin-opened")));
        (left.X + left.Width).Should().BeLessThan(right.X + 1);
        (left.Y + left.Height).Should().BeLessThanOrEqualTo(await phone.Page.EvaluateAsync<float>("() => innerHeight"), "its last row can be reached");

        // Loaded by its address, the page shows its row in the list too.
        await phone.GoAsync(new Uri(phone.Page.Url).PathAndQuery);
        var open = await Phone.BoxAsync(list.Locator(".is-open"));
        open.Y.Should().BeInRange(left.Y, left.Y + left.Height - open.Height);
        phone.ShouldHaveNoErrors();
    }

    [Theory]
    [InlineData(E2EFixture.Chromium)]
    [InlineData(E2EFixture.WebKit)]
    public async Task On_a_phone_a_report_is_a_page_of_its_own_and_Back_leads_to_the_list(string browser)
    {
        await using var phone = await UnlockedAsync(browser, 390);
        await phone.TapAsync(".admin-find > summary");
        await phone.Page.Locator("select[name=area]").SelectOptionAsync("CaloriesAndMaintenance");
        await phone.TapAsync(".admin-find button[type=submit]");
        await phone.Page.WaitForURLAsync("**/admin?*area=CaloriesAndMaintenance*");
        await phone.SettledAsync();
        await phone.NavigateByAsync(() => phone.Page.Locator(".admin-list a.feedback-item").First.TapAsync());

        (await phone.Page.Locator(".admin-list").IsVisibleAsync()).Should().BeFalse();
        (await phone.Page.Locator(".mode-tabs").IsVisibleAsync()).Should().BeFalse();
        (await phone.Page.Locator("main h1").InnerTextAsync()).Should().Be("Calories and maintenance");
        (await phone.Page.Locator(".topbar.is-compact").CountAsync()).Should().Be(0, "its title is in view, so the bar doesn't repeat it");
        await phone.NavigateByAsync(() => phone.TapAsync(".topbar-back"));
        new Uri(phone.Page.Url).PathAndQuery.Should().Be("/admin?area=CaloriesAndMaintenance", "what was left empty stays out of the address");
        await phone.NavigateByAsync(() => phone.TapAsync(".admin-chip"));
        new Uri(phone.Page.Url).PathAndQuery.Should().Be("/admin");
        phone.ShouldHaveNoErrors();
    }

    [Theory]
    [InlineData(E2EFixture.Chromium)]
    [InlineData(E2EFixture.WebKit)]
    public async Task Back_leads_to_the_same_place_in_a_list_its_form_filtered(string browser)
    {
        await using var phone = await UnlockedAsync(browser, 390);
        await phone.TapAsync(".admin-find > summary");
        await phone.Page.Locator("select[name=status]").SelectOptionAsync("all");
        await phone.Page.Locator(".admin-find input[name=q]").FillAsync("calories on Today");
        await phone.NavigateByAsync(() => phone.TapAsync(".admin-find button[type=submit]"));
        var row = phone.Page.Locator(".admin-list a.feedback-item", new() { HasText = "Report 20:" });
        await row.ScrollIntoViewIfNeededAsync();
        var scrolled = await phone.Page.EvaluateAsync<double>("() => scrollY");
        scrolled.Should().BeGreaterThan(500);
        await phone.NavigateByAsync(() => row.EvaluateAsync("el => el.click()"));
        await phone.NavigateByAsync(() => phone.TapAsync(".topbar-back"));
        (await phone.Page.EvaluateAsync<double>("() => scrollY")).Should().BeApproximately(scrolled, 2);
        phone.ShouldHaveNoErrors();
    }

    /// <summary>The planned ones are folded in the list: unfolded, they are so again after Back.</summary>
    [Theory]
    [InlineData(E2EFixture.Chromium)]
    [InlineData(E2EFixture.WebKit)]
    public async Task Back_from_a_planned_report_leads_to_its_place_among_the_planned_ones(string browser)
    {
        await using var phone = await UnlockedAsync(browser, 390);
        await using (var db = app.Db.CreateContext(null))
        {
            var reporter = await db.Users.Select(u => u.Id).FirstAsync();
            db.Feedback.AddRange(Enumerable.Range(1, 15).Select(i => new Feedback
            {
                ClientId = Guid.NewGuid(), UserId = reporter, CreatedAt = DateTimeOffset.UtcNow.AddDays(-9).AddHours(-i), Status = FeedbackStatus.Planned, Area = FeedbackArea.Templates, Message = $"Plan {i}: folders",
            }));
            await db.SaveChangesAsync();
        }

        try
        {
            await phone.GoAsync("/admin");
            await phone.TapAsync("#find > summary");
            await phone.TapAsync("#planned > summary");
            var row = phone.Page.Locator("#planned a.feedback-item", new() { HasText = "Plan 12:" });
            await row.ScrollIntoViewIfNeededAsync();
            var scrolled = await phone.Page.EvaluateAsync<double>("() => scrollY");
            await phone.NavigateByAsync(() => row.EvaluateAsync("el => el.click()"));
            await phone.NavigateByAsync(() => phone.TapAsync(".topbar-back"));
            await ShouldBeThereAsync();
            await phone.NavigateByAsync(() => phone.Page.EvaluateAsync("() => history.forward()"));
            await phone.NavigateByAsync(() => phone.Page.EvaluateAsync("() => history.back()"));
            await ShouldBeThereAsync();
            phone.ShouldHaveNoErrors();

            async Task ShouldBeThereAsync()
            {
                (await phone.Page.Locator("#planned").GetAttributeAsync("open")).Should().NotBeNull();
                (await phone.Page.Locator("#find").GetAttributeAsync("open")).Should().NotBeNull();
                (await phone.Page.EvaluateAsync<double>("() => scrollY")).Should().BeApproximately(scrolled, 2);
            }
        }
        finally
        {
            await using var db = app.Db.CreateContext(null);
            await db.Feedback.IgnoreQueryFilters().Where(f => f.Status == FeedbackStatus.Planned).ExecuteDeleteAsync();
        }
    }

    [Theory]
    [InlineData(E2EFixture.WebKit, 320)]
    [InlineData(E2EFixture.Chromium, 1280)]
    public async Task A_meal_is_read_again_on_its_page_and_a_changed_model_says_how_it_did(string browser, int width)
    {
        await using var phone = await UnlockedAsync(browser, width);
        var user = await app.UserIdAsync(phone);
        int parse;
        await using (var db = app.Db.CreateContext(null))
        {
            parse = await db.ParseRuns.IgnoreQueryFilters().Where(r => r.Saved != null).MaxAsync(r => r.Id);
            var now = DateTimeOffset.UtcNow;
            db.ParseRuns.AddRange(Enumerable.Range(0, 50).Select(i => new ParseRun
            {
                UserId = user, CreatedAt = now.AddDays(i < 25 ? -9 : -3), ConfirmedAt = now, Text = "x", Parsed = "[]", Resolved = "[]", AiModel = "x",
                Corrections = i % 5 == 0 || i < 10 ? Plate.Core.Nutrition.ParseCorrection.GramsChanged : Plate.Core.Nutrition.ParseCorrection.None,
            }));
            db.AdminAudit.AddRange(
                new AdminAudit { At = now.AddDays(-6), Action = "model-set", Target = "parser", Detail = "somebody/a-model-with-a-rather-long-name-2026 -> somebody/another-model-with-a-long-name-2026" },
                new AdminAudit { At = now.AddDays(-5), Action = "model-set", Target = "estimator", Detail = "a/b -> a/c" });
            await db.SaveChangesAsync();
        }

        // The pickers' list, as OpenRouter would give it, and a key, without which there is nothing to read with.
        var cache = app.App.Services.GetRequiredService<IMemoryCache>();
        cache.Set("openrouter-models", (IReadOnlyList<OpenRouterModel>)[new("meta/muse-ember", "Meta", "Muse Ember", 0.1m, 0.4m, false, null, false, null, DateTimeOffset.UtcNow.AddDays(-30))]);
        try
        {
            await using (var scope = app.App.Services.CreateAsyncScope())
            {
                await scope.ServiceProvider.GetRequiredService<OpenRouterSettings>().SetKeyAsync("sk-or-v1-made-up-0123456789wxyz", default);
            }

            await phone.GoAsync($"/admin/parses/{parse}");
            await phone.NavigateByAsync(() => phone.Page.ClickAsync("#again button"));
            await phone.Page.Locator("#again .admin-sides").WaitForAsync();
            (await phone.Page.Locator("#again").InnerTextAsync()).Should().Contain("Then").And.Contain("cooked, roasted").And.Contain("Read again with today's models");
            (await phone.Page.Locator("#again button").IsEnabledAsync()).Should().BeTrue();
            await phone.FitsAsync($"/admin/parses/{parse}", "#again .btn");

            await phone.FitsAsync("/admin/ai/model/parser", "#changes summary");
            await phone.Page.ClickAsync("#changes summary");
            (await phone.Page.Locator("#changes").InnerTextAsync()).Should().Contain("another-model-with-a-long-name-2026").And.Contain("food estimator");
            (await phone.Page.EvaluateAsync<bool>("() => document.documentElement.scrollWidth <= innerWidth && [...document.querySelectorAll('#changes *')].every((e) => e.getBoundingClientRect().right <= innerWidth)")).Should().BeTrue("a long name wraps");
            phone.ShouldHaveNoErrors();
        }
        finally
        {
            cache.Remove("openrouter-models");
            await using var db = app.Db.CreateContext(null);
            await db.AppSettings.Where(s => s.Name == OpenRouterSettings.KeySettingName).ExecuteDeleteAsync();
            await db.ParseRuns.IgnoreQueryFilters().Where(r => r.Text == "x").ExecuteDeleteAsync();
            await db.AdminAudit.Where(a => a.Action == "model-set").ExecuteDeleteAsync();
        }
    }

    /// <summary>What an action left to say stands as far from the bar above it as from the words under it.</summary>
    [Theory]
    [InlineData(E2EFixture.WebKit, 390)]
    [InlineData(E2EFixture.Chromium, 1280)]
    public async Task A_notice_isnt_against_the_bar(string browser, int width)
    {
        await using var phone = await UnlockedAsync(browser, width);
        foreach (var path in new[] { "/admin/people", "/settings", "/train/templates" })
        {
            await phone.GoAsync(path);
            var gaps = await phone.Page.EvaluateAsync<double[]>("""
                () => {
                    const main = document.getElementById("main");
                    main.insertAdjacentHTML("afterbegin", '<div class="banner is-success" style="animation: none"><span>Saved.</span></div>');
                    const words = document.createRange();
                    words.selectNodeContents(main.querySelector(".mode-tab.is-active span, .large-title"));
                    const box = main.querySelector(".banner").getBoundingClientRect();
                    return [box.top - document.querySelector(".topbar").getBoundingClientRect().bottom, words.getBoundingClientRect().top - box.bottom];
                }
                """);
            gaps[0].Should().BeGreaterThanOrEqualTo(12, path);
            gaps[1].Should().BeApproximately(gaps[0] + 4, 5, path);
        }
    }

    [Theory]
    [InlineData(E2EFixture.Chromium)]
    [InlineData(E2EFixture.WebKit)]
    public async Task Back_from_the_third_report_in_a_row_leads_to_the_list_where_it_was(string browser)
    {
        await using var phone = await UnlockedAsync(browser, 390);
        var row = phone.Page.Locator(".admin-list a.feedback-item", new() { HasText = "Report 20:" });
        await row.ScrollIntoViewIfNeededAsync();
        var scrolled = await phone.Page.EvaluateAsync<double>("() => scrollY");
        scrolled.Should().BeGreaterThan(500);
        // Not a tap, which may scroll first.
        await phone.NavigateByAsync(() => row.EvaluateAsync("el => el.click()"));
        await phone.NavigateByAsync(() => phone.TapAsync(".topbar [aria-label=Next]"));
        await phone.NavigateByAsync(() => phone.TapAsync(".topbar [aria-label=Next]"));
        (await phone.Page.Locator(".admin-opened .admin-text").First.InnerTextAsync()).Should().StartWith("Report 22:");

        await phone.NavigateByAsync(() => phone.TapAsync(".topbar-back"));
        new Uri(phone.Page.Url).PathAndQuery.Should().Be("/admin");
        (await phone.Page.EvaluateAsync<double>("() => scrollY")).Should().BeApproximately(scrolled, 2);
        phone.ShouldHaveNoErrors();
    }

    [Theory]
    [InlineData(E2EFixture.Chromium, 320)]
    [InlineData(E2EFixture.WebKit, 390)]
    [InlineData(E2EFixture.WebKit, 1280)]
    public async Task Two_reports_are_answered_in_a_row_and_Undo_brings_the_last_one_back_with_its_reply(string browser, int width)
    {
        await using var phone = await UnlockedAsync(browser, width);
        async Task<string> OpenAsync() => (await phone.Page.Locator(".admin-opened .admin-text").First.InnerTextAsync()).Split(':')[0];
        await phone.NavigateByAsync(() => phone.Page.Locator(".admin-list a[href^='/admin/feedback/']").First.EvaluateAsync("el => el.click()"));
        var first = await OpenAsync();
        var mine = new Uri(phone.Page.Url).AbsolutePath;
        await phone.NavigateByAsync(() => phone.Page.Locator(".admin-answer .btn", new() { HasText = "Planned" }).ClickAsync());
        var second = await OpenAsync();
        second.Should().NotBe(first);
        var address = new Uri(phone.Page.Url).AbsolutePath;
        await phone.Page.Locator("#reply").FillAsync("Fixed, look again.");
        await phone.NavigateByAsync(() => phone.Page.Locator(".admin-answer .btn", new() { HasText = "Fixed" }).ClickAsync());
        (await OpenAsync()).Should().NotBe(second);
        (await phone.Page.Locator("#toast").InnerTextAsync()).Should().Contain("Fixed, with your reply.");
        (await phone.Page.Locator(".admin-fixed").IsVisibleAsync()).Should().BeTrue();

        await phone.NavigateByAsync(() => phone.Page.Locator("#toast button").ClickAsync());
        new Uri(phone.Page.Url).AbsolutePath.Should().Be(address);
        (await OpenAsync()).Should().Be(second);
        (await phone.Page.Locator("#reply").InputValueAsync()).Should().Be("Fixed, look again.");
        await using var db = app.Db.CreateContext(null);
        var ids = new[] { mine, address }.Select(a => int.Parse(a.Split('/')[^1])).ToList();
        (await db.Feedback.IgnoreQueryFilters().Where(f => ids.Contains(f.Id)).OrderByDescending(f => f.CreatedAt).Select(f => f.Status).ToListAsync())
            .Should().Equal(FeedbackStatus.Planned, FeedbackStatus.Seen);
        phone.ShouldHaveNoErrors();
    }

    [Theory]
    [InlineData(E2EFixture.Chromium)]
    [InlineData(E2EFixture.WebKit)]
    public async Task The_other_answers_are_in_a_menu_that_isnt_cut_off(string browser)
    {
        await using var phone = await UnlockedAsync(browser, 320);
        await phone.NavigateByAsync(() => phone.Page.Locator(".admin-list a[href^='/admin/feedback/']").First.EvaluateAsync("el => el.click()"));
        await phone.TapAsync(".admin-answer [data-menu-trigger]");
        var last = phone.Page.Locator(".admin-answer .menu button").Last;
        await phone.Page.Locator(".admin-answer .menu.is-open").WaitForAsync();
        await Assertions.Expect(last).ToBeInViewportAsync(new() { Ratio = 1 });
        await phone.NavigateByAsync(() => phone.Page.Locator(".admin-answer .menu button", new() { HasText = "Ask for more detail" }).TapAsync());
        (await phone.Page.Locator("#toast").InnerTextAsync()).Should().Contain("Needs info.");
        phone.ShouldHaveNoErrors();
    }
}
