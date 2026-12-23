using Plate.Core.Time;
using Plate.Core.Training;
using Plate.Web.Features.Body;
using Plate.Web.Features.Profile;

namespace Plate.Web.Features.Training;

/// <summary>
/// The energy burned in finished workouts (SPEC 14.8). It is calculated when shown and not stored: it follows from the
/// workout's start and end and the weight measured by then.
/// </summary>
public class WorkoutEnergy(BodyweightService bodyweights, ProfileService profiles)
{
    /// <summary>Null for a workout still in progress and for a person who was never weighed.</summary>
    public async Task<int?> KcalAsync(DateTimeOffset startedAt, DateTimeOffset? endedAt, CancellationToken ct)
    {
        var weighIns = await bodyweights.WeighInsAsync(ct);
        if (endedAt is not { } end || weighIns.Count == 0)
        {
            return null;
        }

        // The last weight measured by that day, so a workout keeps its figure when the weight changes later. The first
        // workouts can be from before the first weigh-in; that one is the closest there is.
        var day = UserClock.Today(startedAt, (await profiles.GetAsync(ct)).TimeZoneId);
        var weighIn = weighIns.LastOrDefault(w => w.Date <= day) ?? weighIns[0];
        return EnergyBurned.Kcal(weighIn.WeightKg, end - startedAt);
    }

    /// <summary>The same workouts with their <see cref="HistoryItem.BurnedKcal"/>.</summary>
    public async Task<List<HistoryItem>> WithKcalAsync(IEnumerable<HistoryItem> workouts, CancellationToken ct)
    {
        var result = new List<HistoryItem>();
        foreach (var workout in workouts)
        {
            result.Add(workout with { BurnedKcal = await KcalAsync(workout.StartedAt, workout.EndedAt, ct) });
        }

        return result;
    }
}
