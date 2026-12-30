using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.DependencyInjection;
using Plate.Core.Domain;
using Plate.Web.Data;
using Plate.Web.Integrations;
using System.Text.Json;

namespace Plate.E2E.Tests;

/// <summary>
/// The lines between the rows of a list: at the text between two rows with an icon or a checkbox in front, at the edge of
/// the content beside a row without one, and always up to the card's right edge.
/// </summary>
public class ListLineTests(E2EFixture app) : IClassFixture<E2EFixture>
{
    /// <summary>Every line that is drawn: where it starts and ends in its card, and what the rows above and below it have.</summary>
    private const string Measure = """
        () => {
          const shown = e => { const r = e.getBoundingClientRect(); return r.width > 1 && r.height > 1 && getComputedStyle(e).visibility !== "hidden"; };
          const mark = e => e.querySelector(":scope > .row-icon, :scope > .check-input, :scope.fd-sheet-row > svg:first-child");
          const text = e => mark(e)?.nextElementSibling.getBoundingClientRect().left;
          const content = e => e.getBoundingClientRect().left + parseFloat(getComputedStyle(e).paddingLeft);
          const found = [];
          for (const list of document.querySelectorAll(".list, .fd-sheet-list")) {
            if (!shown(list) || list.matches(".reorder-list")) continue;
            const rows = [...list.querySelectorAll(".row, .field-row, .fd-sheet-row, .inbox-item")].filter(shown), box = list.getBoundingClientRect();
            rows.slice(1).forEach((row, i) => {
              const line = getComputedStyle(row, "::before"), above = rows[i], at = row.getBoundingClientRect();
              // Beside each other in two columns, or the first one of the second column.
              if (line.content === "none" || at.top < above.getBoundingClientRect().bottom - 1) return;
              found.push({
                rows: `${above.innerText.trim().split("\n")[0]} / ${row.innerText.trim().split("\n")[0]}`,
                starts: at.left + parseFloat(line.left), expected: mark(above) && mark(row) ? text(row) : content(row),
                ends: at.right - parseFloat(line.right), edge: list.closest(".sheet-panel") && list.matches(".list") ? at.right : box.right,
                marks: [above, row].filter(mark).length });
            });
          }
          return JSON.stringify(found);
        }
        """;

    private sealed record Line(string Rows, double Starts, double Expected, double Ends, double Edge, int Marks);

    private static async Task<List<Line>> CheckAsync(Phone phone, string where)
    {
        var lines = JsonSerializer.Deserialize<List<Line>>(await phone.Page.EvaluateAsync<string>(Measure), JsonSerializerOptions.Web)!;
        foreach (var line in lines)
        {
            line.Starts.Should().BeApproximately(line.Expected, 1, "the line starts with the rows on {0}: {1}", where, line.Rows);
            line.Ends.Should().BeApproximately(line.Edge, 1, "the line runs to the edge on {0}: {1}", where, line.Rows);
        }

        return lines;
    }

    [Theory]
    [InlineData(E2EFixture.Chromium)]
    [InlineData(E2EFixture.WebKit)]
    public async Task The_lines_of_a_list_start_with_its_rows(string browser)
    {
        await using var phone = await app.SignedInPhoneAsync(browser);
        var template = await phone.CreateTemplateAsync(app, "Upper", "Bench press");
        await phone.PostAsync("/settings/exercises", new() { ["name"] = "Landmine press", ["primaryMuscle"] = "Shoulders", ["equipment"] = "Barbell" });

        int own;
        await using (var db = app.Db.CreateContext(null))
        {
            own = await db.Exercises.IgnoreQueryFilters().Where(e => e.Name == "Landmine press").OrderByDescending(e => e.Id).Select(e => e.Id).FirstAsync();
        }

        async Task<List<Line>> OnAsync(string path)
        {
            await phone.GoAsync(path);
            return await CheckAsync(phone, path);
        }

        // The video's row has an icon and Equipment above it hasn't; Edit, under the video, has one too.
        (await OnAsync($"/train/exercises/{await app.ExerciseIdAsync("Bench press")}")).Should().Contain(l => l.Marks == 1);
        (await OnAsync($"/train/exercises/{own}")).Should().Contain(l => l.Marks == 2).And.Contain(l => l.Marks == 1);
        (await OnAsync($"/train/templates/{template}/add-exercise")).Should().Contain(l => l.Marks == 2);
        (await OnAsync("/settings")).Should().Contain(l => l.Marks == 2);
        foreach (var path in new[] { "/today", "/train", "/settings/training", "/settings/general", "/settings/notifications", "/settings/security", "/settings/profile", "/feedback/new", "/food/add?tab=manual" })
        {
            await OnAsync(path);
        }

        await phone.GoAsync("/food");
        await phone.TapAsync("[data-sheet-open^='add-sheet-']");
        await phone.AnimationsDoneAsync(".sheet:not([hidden]) .sheet-panel");
        (await CheckAsync(phone, "the sheet that adds food")).Should().Contain(l => l.Marks == 2);

        // The sheets of a running workout.
        await phone.StartSessionAsync(template);
        await CheckAsync(phone, "a workout");
        foreach (var sheet in new[] { "exercise", "plates" })
        {
            // The exercise's settings are in its menu, which a script's click needn't open.
            await phone.Page.EvaluateAsync($"() => document.querySelector('main [data-sheet-open={sheet}-sheet]').click()");
            await phone.Page.Locator($"#{sheet}-sheet :is(.list, .plate-stack)").First.WaitForAsync();
            await phone.AnimationsDoneAsync($"#{sheet}-sheet");
            await CheckAsync(phone, $"the {sheet} sheet");
            await phone.Page.ReloadAsync();
        }

        phone.ShouldHaveNoErrors();
    }

    [Theory]
    [InlineData(E2EFixture.Chromium)]
    public async Task The_first_planned_report_starts_its_line_with_the_heading_above_it(string browser)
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
        (await CheckAsync(phone, "the Inbox")).Select(l => l.Marks).Should().Contain([1, 2]);
    }
}
