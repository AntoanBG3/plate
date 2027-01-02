using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.DependencyInjection;
using Plate.Core.Domain;
using Plate.Core.Time;
using Plate.Web.Data;
using Plate.Web.Integrations;
using System.Text.Json;

namespace Plate.E2E.Tests;

/// <summary>The lines between rows run from one edge of their card to the other, whatever the rows have in front (SPEC 7).</summary>
public class ListLineTests(E2EFixture app) : IClassFixture<E2EFixture>
{
    private static string Today => UserClock.Today(DateTimeOffset.UtcNow, UserProfile.DefaultTimeZoneId).ToString("yyyy-MM-dd");

    /// <summary>
    /// Every line across a card, an element's own top border or one drawn with ::before or ::after, and what it leaves
    /// bare. Lines beside each other in two columns count as one. A list in a sheet has no card, so its lines run to the sheet's edges.
    /// </summary>
    private const string Measure = """
        () => {
          const px = parseFloat, cards = new Map();
          const shown = (e) => { const r = e.getBoundingClientRect(); return r.width > 1 && (r.height > 1 || e.matches("[role=separator]")) && !e.closest("[hidden]") && getComputedStyle(e).visibility !== "hidden"; };
          const card = (e) => {
            for (; e && e !== document.body; e = e.parentElement) {
              // The end rows of a list with menus are round like the card they are in.
              if (e.matches(".list > *")) continue;
              const c = getComputedStyle(e);
              if (e.matches(".sheet-panel .list") || (px(c.borderTopLeftRadius) + px(c.borderBottomLeftRadius) > 0 && c.backgroundColor !== "rgba(0, 0, 0, 0)")) return e;
            }
          };
          const add = (from, left, right, y, row) => {
            const on = card(from), lines = cards.get(on) ?? new Map();
            if (on) cards.set(on, lines.set(Math.round(y), [...lines.get(Math.round(y)) ?? [], { left, right, y, row }]));
          };
          const across = (c) => px(c.borderTopWidth) > 0 && c.borderTopStyle === "solid" && !(px(c.borderLeftWidth) + px(c.borderRightWidth) + px(c.borderBottomWidth));
          // The page behind an open sheet is drawn smaller, so only the sheet is measured.
          const root = document.querySelector("body.sheet-open .sheet:not([hidden]) .sheet-panel") ?? document.body;
          for (const e of root.querySelectorAll("*")) {
            if (e.closest("svg, .tabbar, .topbar") || !shown(e)) continue;
            const r = e.getBoundingClientRect();
            if (across(getComputedStyle(e))) add(e.parentElement, r.left, r.right, r.top, e);
            for (const part of ["::before", "::after"]) {
              const c = getComputedStyle(e, part);
              if (c.content === "none" || !across(c)) continue;
              if (c.position === "absolute") add(e, r.left + px(c.left), r.left + px(c.left) + px(c.width), r.top + px(c.top), e);
              // The empty place beside the last of an odd number of rows.
              else add(e, r.right - px(c.width), r.right, [...e.children].filter(shown).at(-1).getBoundingClientRect().top, e);
            }
          }
          return JSON.stringify([...cards].flatMap(([on, lines]) => [...lines.values()].map((parts) => {
            const edge = on.matches(".sheet-panel .list") ? on.closest(".sheet-panel") : on, c = getComputedStyle(edge), r = edge.getBoundingClientRect();
            // Inside the card's own border, which a menu has.
            const box = { left: r.left + px(c.borderLeftWidth), right: r.right - px(c.borderRightWidth) }, first = on.getBoundingClientRect().top;
            let at = box.left, bare = 0;
            for (const p of parts.sort((a, b) => a.left - b.left)) { bare = Math.max(bare, p.left - at); at = Math.max(at, p.right); }
            return { row: `${parts[0].row.className}: ${parts[0].row.innerText.trim().split("\n")[0]}`, bare: Math.max(bare, box.right - at), over: Math.max(at - box.right, box.left - parts[0].left), top: parts[0].y - first };
          })));
        }
        """;

    private sealed record Line(string Row, double Bare, double Over, double Top);

    /// <summary>Checks every line on the page and returns how many there are.</summary>
    internal static async Task<int> CheckAsync(Phone phone, string where)
    {
        var lines = JsonSerializer.Deserialize<List<Line>>(await phone.Page.EvaluateAsync<string>(Measure), JsonSerializerOptions.Web)!;
        foreach (var line in lines)
        {
            line.Bare.Should().BeLessThan(1, "the line runs from edge to edge on {0}: {1}", where, line.Row);
            line.Over.Should().BeLessThan(1, "the line stays in its card on {0}: {1}", where, line.Row);
            line.Top.Should().BeGreaterThan(1, "the first row has no line above it on {0}: {1}", where, line.Row);
        }

        return lines.Count;
    }

    [Theory]
    [InlineData(E2EFixture.Chromium, 390)]
    [InlineData(E2EFixture.WebKit, 390)]
    [InlineData(E2EFixture.Chromium, 1280)]
    [InlineData(E2EFixture.WebKit, 1280)]
    public async Task The_lines_of_a_list_run_from_edge_to_edge(string browser, int width)
    {
        await using var phone = await app.SignedInPhoneAsync(browser, width);
        var template = await phone.CreateTemplateAsync(app, "Upper", "Bench press", "Barbell row", "Overhead press");
        await phone.CreateTemplateAsync(app, "Lower", "Squat");
        // Three rows leave an empty place in two columns.
        await phone.CreateTemplateAsync(app, "Arms", "Barbell curl");
        foreach (var (name, kcal) in new[] { ("Soup", "300"), ("Bread", "200"), ("Yogurt", "150") })
        {
            await phone.PostAsync("/food/quick", new() { ["date"] = Today, ["meal"] = "Lunch", ["description"] = name, ["kcal"] = kcal, ["protein"] = "10" });
        }

        foreach (var path in new[]
        {
            "/train", "/train/templates", "/train/plans", $"/train/templates/{template}/add-exercise", $"/train/templates/{template}/reorder",
            $"/train/exercises/{await app.ExerciseIdAsync("Bench press")}", "/train/exercises", "/food", "/food/add?tab=manual", "/food/add?tab=search&q=chicken",
            "/settings", "/settings/training", "/settings/general", "/settings/profile", "/settings/security",
        })
        {
            await phone.GoAsync(path);
            (await CheckAsync(phone, path)).Should().BePositive("{0} has rows", path);
        }

        await phone.GoAsync("/settings/features");
        var switches = FeatureSwitches.All.GroupBy(f => f.Group).Sum(g => g.Count() - 1);
        (await CheckAsync(phone, "Features")).Should().Be(switches, "every switch but the first of its card has a line above it");

        // A search hides the first rows and leaves three.
        await phone.GoAsync("/train/exercises");
        await phone.Page.Locator("input[data-filter]").FillAsync("fly");
        await phone.Page.Locator(".row", new() { HasText = "Decline bench press" }).WaitForAsync(new() { State = Microsoft.Playwright.WaitForSelectorState.Hidden });
        (await CheckAsync(phone, "a search")).Should().BePositive();

        await phone.GoAsync("/food");
        await phone.TapAsync("[data-sheet-open^='add-sheet-']");
        await phone.AnimationsDoneAsync(".sheet:not([hidden]) .sheet-panel");
        (await CheckAsync(phone, "the sheet that adds food")).Should().BePositive();

        await phone.GoAsync("/food/add?tab=text");
        await phone.Page.FillAsync("textarea[name=text]", "200 g salmon, 150 g cooked rice");
        await phone.NavigateByAsync(() => phone.Page.Locator("form[action='/food/parse'] button[type=submit]").ClickAsync());
        (await CheckAsync(phone, "Check foods")).Should().BePositive();

        // The sheets of a running workout.
        await phone.StartSessionAsync(template);
        var rows = await CheckAsync(phone, "a workout");
        await phone.Page.Locator(".exercise [data-menu-trigger]").First.TapAsync();
        await phone.AnimationsDoneAsync(".menu.is-open");
        (await CheckAsync(phone, "an exercise's menu")).Should().Be(rows + 3, "the menu has four groups");
        foreach (var (sheet, from) in new[] { ("exercise", "[hx-get*='/settings']"), ("plates", "") })
        {
            // The exercise's settings are in its menu, which a script's click needn't open.
            await phone.Page.EvaluateAsync($"() => document.querySelector(\"main [data-sheet-open={sheet}-sheet]{from}\").click()");
            await phone.Page.Locator($"#{sheet}-sheet :is(.list, .barbell)").First.WaitForAsync();
            await phone.AnimationsDoneAsync($"#{sheet}-sheet");
            await CheckAsync(phone, $"the {sheet} sheet");
            await phone.Page.ReloadAsync();
        }

        phone.ShouldHaveNoErrors();
    }

    [Theory]
    [InlineData(E2EFixture.Chromium)]
    public async Task The_lines_of_the_planned_reports_run_from_edge_to_edge(string browser)
    {
        await using var phone = await AdminUnlockFlowTests.DevAsync(app, browser, 390, () => { });
        await using (var db = app.Db.CreateContext(null))
        {
            var reporter = await db.Users.Select(u => u.Id).FirstAsync();
            db.Feedback.AddRange(Enumerable.Range(1, 2).Select(i => new Feedback
            {
                ClientId = Guid.NewGuid(), UserId = reporter, CreatedAt = DateTimeOffset.UtcNow.AddHours(-i), Status = FeedbackStatus.Planned, Area = FeedbackArea.Templates, Message = $"Plan {i}",
            }));
            await db.SaveChangesAsync();
        }

        await phone.GoAsync("/admin/unlock");
        await phone.Page.WaitForURLAsync(url => new Uri(url).AbsolutePath == "/admin");
        await phone.Page.EvaluateAsync("() => document.querySelector('#planned').open = true");
        (await CheckAsync(phone, "the Inbox")).Should().BeGreaterThan(1);
    }
}
