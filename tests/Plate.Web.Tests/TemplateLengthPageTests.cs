using System.Net;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;

namespace Plate.Web.Tests;

/// <summary>How long a workout takes, where it is picked (SPEC 5.17, 7).</summary>
public class TemplateLengthPageTests(AppFixture host) : IClassFixture<AppFixture>
{
    [Fact]
    public async Task Train_and_Today_say_about_how_long_it_takes()
    {
        var (client, id) = await host.App.SignedInUserAsync();
        await using var s = new UserScope(host.Db, id);
        var squat = await s.Db.Exercises.Where(e => e.Name == "Squat" && e.OwnerUserId == null).Select(e => e.Id).SingleAsync();
        var legs = await s.Templates.CreateAsync("Legs", default);
        WebUtility.HtmlDecode(await client.GetStringAsync("/today")).Should().Contain("0 exercises</p>", "an empty template takes no time");
        for (var i = 0; i < 2; i++) await s.Templates.AddExerciseAsync(legs.Id, squat, default);

        // 2 × 3 sets of 45 s and the profile's 2 minutes of rest.
        WebUtility.HtmlDecode(await client.GetStringAsync("/train")).Should().Contain("about 17 min · Squat, Squat");
        WebUtility.HtmlDecode(await client.GetStringAsync("/today")).Should().Contain("2 exercises · about 17 min");

        await s.Db.Profiles.ExecuteUpdateAsync(p => p.SetProperty(x => x.DefaultRestSeconds, 75));
        WebUtility.HtmlDecode(await client.GetStringAsync("/train")).Should().Contain("about 12 min");
    }
}
