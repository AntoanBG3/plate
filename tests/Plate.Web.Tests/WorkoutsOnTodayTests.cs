using Plate.Core.Domain;
using System.Net;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Plate.Core.Training;

namespace Plate.Web.Tests;

/// <summary>Hiding workouts on Today (SPEC 7), and the card there that says there are notifications (SPEC 6.9).</summary>
public class WorkoutsOnTodayTests(AppFixture host) : IClassFixture<AppFixture>
{
    private const string Section = "data-workout>";
    private const string UpNext = "data-up-next";

    private readonly AppFactory app = host.App;

    private async Task<bool> ShownAsync(string userId)
    {
        await using var db = host.Db.CreateContext(userId);
        return await db.Profiles.Select(p => (p.HiddenFeatures & HiddenFeatures.Workouts) == 0).SingleAsync();
    }

    private async Task HideAsync(string userId)
    {
        await using var db = host.Db.CreateContext(userId);
        await db.Profiles.ExecuteUpdateAsync(p => p.SetProperty(x => x.HiddenFeatures, x => x.HiddenFeatures | HiddenFeatures.Workouts));
    }

    private static async Task<string> TodayAsync(HttpClient client) => WebUtility.HtmlDecode(await client.GetStringAsync("/today"));

    [Fact]
    public async Task Someone_who_does_not_track_workouts_hides_them_and_can_undo_it()
    {
        var (client, userId) = await app.SignedInUserAsync();
        var (_, other) = await app.SignedInUserAsync();
        (await TodayAsync(client)).Should().Contain(Section).And.Contain("I don't track workouts");

        var token = await AppFactory.TokenAsync(client, "/today");
        (await AppFactory.PostAsync(client, "/today/workouts/hide", token)).StatusCode.Should().Be(HttpStatusCode.Redirect);

        (await TodayAsync(client)).Should().NotContain(Section).And.Contain("data-undo-url=\"/today/workouts/show\"");
        (await TodayAsync(client)).Should().NotContain(Section).And.NotContain("data-undo-url");
        (await ShownAsync(other)).Should().BeTrue();

        await AppFactory.PostAsync(client, "/today/workouts/show", token);
        (await TodayAsync(client)).Should().Contain(Section);
    }

    [Fact]
    public async Task The_switch_in_Settings_hides_the_next_workout_but_not_one_in_progress_or_finished_today()
    {
        var (client, userId) = await app.SignedInUserAsync();
        await using var user = new UserScope(host.Db, userId);
        var template = await user.Templates.CreateAsync("Upper A", default);
        (await TodayAsync(client)).Should().Contain(UpNext);

        var token = await AppFactory.TokenAsync(client, "/settings/training");
        var form = new Dictionary<string, string> { ["autosave"] = "true", ["showWorkoutsOnToday"] = "false" };
        (await AppFactory.PostAsync(client, "/settings/training", token, form)).StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await TodayAsync(client)).Should().NotContain(Section).And.NotContain("Upper A");

        var session = await user.Sessions.StartAsync(template.Id, default);
        await HideAsync(userId);
        (await TodayAsync(client)).Should().Contain(Section).And.Contain("Resume workout");
        await user.Sessions.FinishAsync(session.Id, default);
        (await TodayAsync(client)).Should().Contain("data-done-today").And.NotContain(UpNext);
    }

    [Fact]
    public async Task The_switch_turns_workouts_on_and_a_page_without_it_changes_nothing()
    {
        var (client, userId) = await app.SignedInUserAsync();
        var token = await AppFactory.TokenAsync(client, "/settings/training");
        // As the browser sends them: a switch that is on comes with the hidden field after it.
        Task<HttpResponseMessage> SaveAsync(params string[] values) => client.PostAsync("/settings/training", new FormUrlEncodedContent(
            values.Select(v => new KeyValuePair<string, string>("showWorkoutsOnToday", v)).Append(new("__RequestVerificationToken", token)).Append(new("requestId", $"{Guid.NewGuid()}"))));

        await SaveAsync();
        (await ShownAsync(userId)).Should().BeTrue("a page opened before the switch existed doesn't send it");
        await SaveAsync("false");
        (await ShownAsync(userId)).Should().BeFalse();
        await SaveAsync();
        (await ShownAsync(userId)).Should().BeFalse("nor does it turn them on");
        await SaveAsync("true", "false");
        (await ShownAsync(userId)).Should().BeTrue();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Starting_a_workout_brings_workouts_back(bool fromTemplate)
    {
        var (client, userId) = await app.SignedInUserAsync();
        await using var user = new UserScope(host.Db, userId);
        int? templateId = fromTemplate ? (await user.Templates.CreateAsync("Upper A", default)).Id : null;
        await HideAsync(userId);

        await AppFactory.PostAsync(client, "/train/start", await AppFactory.TokenAsync(client, "/train"), templateId is { } id ? new() { ["templateId"] = $"{id}" } : null);

        (await user.Sessions.GetActiveAsync(default))!.TemplateId.Should().Be(templateId);
        (await ShownAsync(userId)).Should().BeTrue();
    }

    [Fact]
    public async Task Making_a_template_brings_workouts_back()
    {
        var (_, userId) = await app.SignedInUserAsync();
        await HideAsync(userId);
        int id;
        await using (var user = new UserScope(host.Db, userId))
        {
            id = (await user.Templates.CreateAsync("Upper A", default)).Id;
        }
        (await ShownAsync(userId)).Should().BeTrue("a new template");

        await HideAsync(userId);
        await using (var user = new UserScope(host.Db, userId))
        {
            await user.Templates.DuplicateAsync(id, name => name + " (copy)", default);
        }
        (await ShownAsync(userId)).Should().BeTrue("a copy");

        await HideAsync(userId);
        await using (var user = new UserScope(host.Db, userId))
        {
            await user.Templates.CreateFromStarterPlanAsync(StarterPlans.FullBody2Id, name => name, default);
        }
        (await ShownAsync(userId)).Should().BeTrue("a starting plan");
    }

    [Fact]
    public async Task The_notifications_card_speaks_of_rests_only_to_someone_with_workouts()
    {
        var (client, userId) = await app.SignedInUserAsync();
        var today = await TodayAsync(client);
        today.Should().MatchRegex("data-module=\"push-card\" data-key=\"[A-Za-z0-9_-]{87}\" hidden").And.Contain("when your rest is over");

        await HideAsync(userId);

        (await TodayAsync(client)).Should().Contain("data-module=\"push-card\"").And.NotContain("when your rest is over").And.Contain("at the time you choose");
    }

    [Fact]
    public async Task Starting_a_session_preserves_switches_changed_on_another_device()
    {
        var (_, id) = await app.SignedInUserAsync();
        await HideAsync(id);
        await using var s = new UserScope(host.Db, id);
        await s.Db.Profiles.SingleAsync();
        await using var other = host.Db.CreateContext(id);
        await other.Profiles.ExecuteUpdateAsync(p => p.SetProperty(x => x.HiddenFeatures, x => x.HiddenFeatures | HiddenFeatures.DayNotes));
        await s.Sessions.StartAsync(null, default);
        var saved = await other.Profiles.SingleAsync();
        saved.HiddenFeatures.Enabled(HiddenFeatures.DayNotes).Should().BeFalse();
        saved.ShowWorkoutsOnToday.Should().BeTrue();
    }
}
