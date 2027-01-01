using Microsoft.EntityFrameworkCore;
using Plate.Core.Domain;

namespace Plate.E2E.Tests;

/// <summary>Exercise each width, language and theme combination, alternating browser engines.</summary>
public static class PhoneLayouts
{
    public static IEnumerable<object[]> Cases()
    {
        foreach (var width in new[] { 320, 390 })
        foreach (var bulgarian in new[] { false, true })
        foreach (var theme in new[] { Theme.Dark, Theme.Light })
        {
            var chromium = (width == 320) ^ bulgarian ^ (theme == Theme.Light);
            yield return [chromium ? E2EFixture.Chromium : E2EFixture.WebKit, width, bulgarian, theme];
        }
    }

    public static async Task SetLayoutAsync(this Phone phone, E2EFixture app, bool bulgarian, Theme theme)
    {
        await phone.WithTargetsAsync(app, bulgarian);
        await using var db = app.Db.CreateContext(await app.UserIdAsync(phone));
        await db.Profiles.ExecuteUpdateAsync(p => p.SetProperty(x => x.Theme, theme));
    }
}
