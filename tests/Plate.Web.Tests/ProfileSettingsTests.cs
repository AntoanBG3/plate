using System.Net;
using FluentAssertions;
using Plate.Core.Domain;
using Microsoft.EntityFrameworkCore;

namespace Plate.Web.Tests;

public class ProfileSettingsTests(AppFixture host) : IClassFixture<AppFixture>
{
    private readonly PostgresFixture db = host.Db;
    private readonly AppFactory app = host.App;

    private static Dictionary<string, string> Form() => new()
    {
        ["displayName"] = "Test",
        ["sex"] = "Male",
        ["birthYear"] = "1996",
        ["heightCm"] = "180",
    };

    private static Dictionary<string, string> GoalForm(string activity = "LowActive") => new()
    {
        ["activityLevel"] = activity,
        ["goal"] = "Maintain",
    };

    [Theory]
    [InlineData("English", "Contains information from <a ", ", which is made available under the <a ")]
    [InlineData("Bulgarian", "Съдържа информация от <a ", ", която се предоставя при условията на <a ")]
    public async Task Settings_says_where_the_product_data_is_from_and_links_its_licence(string language, string start, string middle)
    {
        var (client, _) = await app.SignedInClientAsync();
        await AppFactory.PostAsync(client, "/settings/appearance", await AppFactory.TokenAsync(client, "/settings"),
            new() { ["theme"] = "Dark", ["language"] = language });

        var html = await client.GetStringAsync("/settings");

        html.Should().Contain(start).And.Contain(middle)
            .And.Contain("href=\"https://world.openfoodfacts.org\"")
            .And.Contain("href=\"https://opendatacommons.org/licenses/odbl/1-0/\"");
    }

    [Fact]
    public void The_licence_of_the_product_data_is_shipped_beside_it()
    {
        var notice = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Data", "Seed", "NOTICE.txt"));

        notice.Should().Contain("bg-foods.csv").And.Contain("https://opendatacommons.org/licenses/odbl/1-0/");
    }

    [Fact]
    public async Task The_activity_level_is_saved_and_shown_checked()
    {
        var (client, _) = await app.SignedInClientAsync();
        var token = await AppFactory.TokenAsync(client, "/settings/goal");

        var response = await AppFactory.PostAsync(client, "/settings/goal", token, GoalForm(activity: "Active"));

        AppFactory.IsRedirectTo(response, "/settings/goal").Should().BeTrue();
        var html = await client.GetStringAsync("/settings/goal");
        html.Should().MatchRegex("name=\"activityLevel\" value=\"Active\" checked");
    }

    [Fact]
    public async Task Saved_on_change_the_goal_answers_with_todays_protein_note_and_no_notice()
    {
        var (client, _) = await app.SignedInClientAsync();
        var token = await AppFactory.TokenAsync(client, "/settings/goal");
        var form = GoalForm();
        form["autosave"] = "true";
        form["proteinGramsPerKg"] = "2";

        var response = await AppFactory.PostAsync(client, "/settings/goal", token, form);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        (await response.Content.ReadAsStringAsync()).Should().Contain("id=\"protein-note\" hx-swap-oob=\"true\"");
        var html = await client.GetStringAsync("/settings/goal");
        html.Should().Contain("name=\"proteinGramsPerKg\" value=\"2\"").And.NotContain("Profile saved.");
    }

    [Theory]
    [InlineData("1950", "1", true)]
    [InlineData("1950", "1.2", false)]
    [InlineData("1996", "1", false)]
    public async Task A_low_protein_value_from_65_warns_under_the_field_on_the_page_and_when_saved_on_change(string birthYear, string protein, bool warns)
    {
        var (client, _) = await app.SignedInClientAsync();
        var token = await AppFactory.TokenAsync(client, "/settings/goal");
        var profile = Form();
        profile["birthYear"] = birthYear;
        await AppFactory.PostAsync(client, "/settings/profile", token, profile);
        var form = GoalForm();
        form["autosave"] = "true";
        form["proteinGramsPerKg"] = protein;

        var saved = await (await AppFactory.PostAsync(client, "/settings/goal", token, form)).Content.ReadAsStringAsync();
        var page = await client.GetStringAsync("/settings/goal");

        const string warning = "<div id=\"protein-warning\"[^>]*>\\s*<p[^>]*>From 65";
        System.Text.RegularExpressions.Regex.IsMatch(saved, warning).Should().Be(warns);
        System.Text.RegularExpressions.Regex.IsMatch(page, warning).Should().Be(warns);
        System.Text.RegularExpressions.Regex.Count(page, "From 65, under").Should().Be(warns ? 1 : 0, "it isn't in the ? as well");
    }

    [Fact]
    public async Task Saved_on_change_the_profile_answers_with_nothing()
    {
        var (client, _) = await app.SignedInClientAsync();
        var token = await AppFactory.TokenAsync(client, "/settings/profile");
        var form = Form();
        form["autosave"] = "true";
        form["heightCm"] = "175";

        var response = await AppFactory.PostAsync(client, "/settings/profile", token, form);

        response.StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await client.GetStringAsync("/settings/profile")).Should().Contain("name=\"heightCm\" value=\"175\"").And.NotContain("Profile saved.");
    }

    [Fact]
    public async Task The_goal_weight_is_saved_shown_in_the_hub_and_kept_while_maintaining()
    {
        var (client, _) = await app.SignedInClientAsync();
        var token = await AppFactory.TokenAsync(client, "/settings/goal");
        async Task SaveAsync(string goal, string? goalWeight)
        {
            var form = new Dictionary<string, string> { ["activityLevel"] = "LowActive", ["goal"] = goal };
            if (goal != "Maintain") form["targetRatePercentPerWeek"] = "0.5";
            if (goalWeight is not null) form["goalWeightKg"] = goalWeight;
            AppFactory.IsRedirectTo(await AppFactory.PostAsync(client, "/settings/goal", token, form), "/settings/goal").Should().BeTrue();
        }

        async Task<string> HubAsync() => WebUtility.HtmlDecode(await client.GetStringAsync("/settings"));

        await SaveAsync("Cut", "78,5");
        (await client.GetStringAsync("/settings/goal")).Should().Contain("name=\"goalWeightKg\" value=\"78.5\"");
        (await HubAsync()).Should().Contain("Cut · to 78.5 kg · 0.5% a week · Low active");

        // The browser doesn't send the field on Maintain, which must not be taken for an emptied one.
        await SaveAsync("Maintain", null);
        (await HubAsync()).Should().Contain("Maintain · Low active");
        await SaveAsync("Maintain", "90");
        (await client.GetStringAsync("/settings/goal")).Should().Contain("name=\"goalWeightKg\" value=\"78.5\"");

        await SaveAsync("Cut", "");
        (await HubAsync()).Should().Contain("Cut · 0.5% a week · Low active");
    }

    [Theory]
    [InlineData("29.9")]
    [InlineData("300.1")]
    public async Task A_goal_weight_nobody_can_weigh_in_at_is_refused(string goalWeight)
    {
        var (client, _) = await app.SignedInClientAsync();
        var token = await AppFactory.TokenAsync(client, "/settings/goal");

        var response = await AppFactory.PostAsync(client, "/settings/goal", token, new()
        {
            ["activityLevel"] = "LowActive", ["goal"] = "Cut", ["targetRatePercentPerWeek"] = "0.5", ["goalWeightKg"] = goalWeight,
        });

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await response.Content.ReadAsStringAsync()).Should().Be("Goal weight must be between 30 and 300 kg.");
    }

    // Each page posts only its own fields; the others must keep their values.
    [Fact]
    public async Task Saving_one_page_leaves_the_fields_of_the_others_alone()
    {
        var (client, id) = await app.SignedInUserAsync();
        var token = await AppFactory.TokenAsync(client, "/settings");
        await AppFactory.PostAsync(client, "/settings/goal", token, new()
        {
            ["activityLevel"] = "Active", ["goal"] = "Cut", ["targetRatePercentPerWeek"] = "0.5", ["goalWeightKg"] = "78", ["proteinGramsPerKg"] = "2.2", ["initialMaintenanceKcal"] = "2600",
        });
        await AppFactory.PostAsync(client, "/settings/training", token, new() { ["defaultWeightIncrementKg"] = "5", ["defaultWorkingSets"] = "4", ["defaultRestSeconds"] = "90", ["barWeightKg"] = "15", ["platesKg"] = "10" });
        await AppFactory.PostAsync(client, "/settings/time-zone", token, new() { ["timeZoneId"] = "Europe/London" });
        var profile = Form();
        profile["heightCm"] = "172";
        AppFactory.IsRedirectTo(await AppFactory.PostAsync(client, "/settings/profile", token, profile), "/settings/profile").Should().BeTrue();

        await using var ctx = db.CreateContext(null);
        var saved = await ctx.Profiles.IgnoreQueryFilters().AsNoTracking().SingleAsync(p => p.UserId == id);
        (saved.HeightCm, saved.ActivityLevel, saved.Goal, saved.TargetRatePercentPerWeek, saved.GoalWeightKg, saved.ProteinGramsPerKg, saved.InitialMaintenanceKcal)
            .Should().Be((172, ActivityLevel.Active, Goal.Cut, 0.5m, 78m, 2.2m, 2600));
        (saved.DefaultWeightIncrementKg, saved.DefaultWorkingSets, saved.DefaultRestSeconds, saved.BarWeightKg, saved.TimeZoneId).Should().Be((5m, 4, 90, 15m, "Europe/London"));
        saved.PlatesKg.Should().Equal(10m);
    }

    // The hub is a list of pages, each row saying what is set now (SPEC 7).
    [Fact]
    public async Task The_hub_links_each_page_with_what_is_set_now()
    {
        var (client, _) = await app.SignedInClientAsync();
        var token = await AppFactory.TokenAsync(client, "/settings");
        await AppFactory.PostAsync(client, "/settings/goal", token, new() { ["activityLevel"] = "LowActive", ["goal"] = "Cut", ["targetRatePercentPerWeek"] = "0.5" });

        var html = await client.GetStringAsync("/settings");

        foreach (var page in new[] { "profile", "goal", "training", "exercises", "general", "security" })
        {
            html.Should().Contain($"href=\"/settings/{page}\"");
            (await client.GetAsync($"/settings/{page}")).StatusCode.Should().Be(HttpStatusCode.OK, page);
        }

        WebUtility.HtmlDecode(html).Should().Contain("Cut · 0.5% a week · Low active").And.Contain("Bar 20 kg · +2.5 kg at top reps · 3 sets · Rest 2:00").And.Contain("Password only");
        html.Should().NotContain("name=\"heightCm\"", "the fields are on their own pages");
    }

    [Theory]
    [InlineData("Cut")]
    [InlineData("Bulk")]
    public async Task A_cut_or_bulk_without_a_rate_is_refused(string goal)
    {
        var (client, _) = await app.SignedInClientAsync();
        var token = await AppFactory.TokenAsync(client, "/settings/goal");
        var form = GoalForm();
        form["goal"] = goal;

        var response = await AppFactory.PostAsync(client, "/settings/goal", token, form);

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await response.Content.ReadAsStringAsync()).Should().Be("Enter a weekly rate for a cut or bulk.");
    }

    [Fact]
    public async Task The_time_zone_is_picked_from_a_list()
    {
        var (client, _) = await app.SignedInClientAsync();
        var html = await client.GetStringAsync("/settings/general");
        html.Should().MatchRegex("<select id=\"timeZoneId\" name=\"timeZoneId\">")
            .And.Contain("<option value=\"Europe/Sofia\" selected=\"selected\">Sofia</option>")
            .And.Contain("<optgroup label=\"America\">");
    }

    [Theory]
    [InlineData("birthYear", "2015")]      // 11 years old
    [InlineData("heightCm", "250")]
    [InlineData("displayName", "An unreasonably long display name of more than fifty characters")]
    public async Task Values_outside_the_limits_are_refused(string field, string value)
    {
        var (client, _) = await app.SignedInClientAsync();
        var token = await AppFactory.TokenAsync(client, "/settings");

        var form = Form();
        form[field] = value;
        var response = await AppFactory.PostAsync(client, "/settings/profile", token, form);

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task Settings_inputs_take_their_ranges_from_the_limits()
    {
        var (client, _) = await app.SignedInClientAsync();

        var html = await client.GetStringAsync("/settings/profile");

        var year = DateTime.UtcNow.Year;
        html.Should().Contain($"name=\"birthYear\" min=\"{year - 100}\" max=\"{year - 18}\"");
        html.Should().Contain("name=\"displayName\" value=\"Test\" maxlength=\"50\"");

        var training = await client.GetStringAsync("/settings/training");
        training.Should().Contain("name=\"defaultWorkingSets\" value=\"3\" min=\"1\" max=\"20\"");
        training.Should().Contain("name=\"defaultRestSeconds\" value=\"120\" min=\"0\" max=\"1800\"");
    }

    [Fact]
    public async Task Default_rest_outside_the_limits_is_refused()
    {
        var (client, _) = await app.SignedInClientAsync();
        var token = await AppFactory.TokenAsync(client, "/settings/training");

        var response = await AppFactory.PostAsync(client, "/settings/training", token, new()
        {
            ["defaultWeightIncrementKg"] = "2.5",
            ["defaultRestSeconds"] = "-1",
            ["barWeightKg"] = "20",
        });

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await response.Content.ReadAsStringAsync()).Should().Be("Rest must be between 0 and 1800 seconds.");
    }

    [Fact]
    public async Task Default_working_sets_outside_the_limits_is_refused()
    {
        var (client, _) = await app.SignedInClientAsync();
        var token = await AppFactory.TokenAsync(client, "/settings/training");

        var response = await AppFactory.PostAsync(client, "/settings/training", token, new()
        {
            ["defaultWeightIncrementKg"] = "2.5",
            ["defaultWorkingSets"] = "0",
            ["defaultRestSeconds"] = "120",
            ["barWeightKg"] = "20",
        });

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await response.Content.ReadAsStringAsync()).Should().Be("Working sets must be between 1 and 20.");
    }

    [Fact]
    public async Task Default_rest_can_be_set_to_zero_and_shows_on_the_hub()
    {
        var (client, _) = await app.SignedInClientAsync();
        var token = await AppFactory.TokenAsync(client, "/settings/training");

        var response = await AppFactory.PostAsync(client, "/settings/training", token, new()
        {
            ["autosave"] = "true",
            ["defaultWeightIncrementKg"] = "2.5",
            ["defaultWorkingSets"] = "4",
            ["defaultRestSeconds"] = "0",
            ["barWeightKg"] = "20",
        });

        response.StatusCode.Should().Be(HttpStatusCode.NoContent);
        var training = await client.GetStringAsync("/settings/training");
        training.Should().Contain("name=\"defaultWorkingSets\" value=\"4\"").And.Contain("name=\"defaultRestSeconds\" value=\"0\"");
        WebUtility.HtmlDecode(await client.GetStringAsync("/settings")).Should().Contain("Bar 20 kg · +2.5 kg at top reps · 4 sets · Rest 0:00");
    }
}
