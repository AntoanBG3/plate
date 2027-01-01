using FluentAssertions;
using Microsoft.EntityFrameworkCore;

namespace Plate.Web.Tests;

public class FeatureSettingsTests(AppFixture host) : IClassFixture<AppFixture>
{
    [Fact]
    public async Task Switches_are_scoped_to_the_account_and_update_the_old_controls()
    {
        var (client, id) = await host.App.SignedInUserAsync();
        var (other, _) = await host.App.SignedInUserAsync();
        (await client.GetStringAsync("/settings")).Should().Contain("/settings/features");
        var token = await AppFactory.TokenAsync(client, "/settings/features");
        var response = await AppFactory.PostAsync(client, "/settings/features", token,
            new() { ["feature"] = "RateSets", ["enabled"] = "true", ["autosave"] = "true" });
        response.IsSuccessStatusCode.Should().BeTrue();
        (await client.GetStringAsync("/settings/training")).Should().MatchRegex("name=\"trackRpe\"[^>]*checked");
        (await other.GetStringAsync("/settings/training")).Should().NotMatchRegex("name=\"trackRpe\"[^>]*checked");
        await using var db = host.Db.CreateContext(id);
        var profile = await db.Profiles.SingleAsync();
        profile.WeeklySummaryEnabled.Should().BeTrue();
        profile.ShowWorkoutsOnToday.Should().BeTrue();
    }
}
