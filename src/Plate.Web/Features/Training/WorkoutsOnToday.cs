using Plate.Core.Domain;
using Plate.Web.Data;
using Microsoft.EntityFrameworkCore;

namespace Plate.Web.Features.Training;

public static class WorkoutsOnToday
{
    /// <summary>
    /// Whoever makes a template or starts a workout trains with the app: Today suggests workouts again if they were hidden
    /// (SPEC 7). Saved with the caller's own change.
    /// </summary>
    public static async Task ShowWorkoutsOnTodayAsync(this AppDbContext db, CancellationToken ct)
    {
        if (await db.Profiles.SingleOrDefaultAsync(p => (p.HiddenFeatures & HiddenFeatures.Workouts) != 0, ct) is { } profile)
        {
            profile.ShowWorkoutsOnToday = true;
        }
    }
}
