using Microsoft.EntityFrameworkCore;
using Plate.Core.Time;
using Plate.Core.Training;
using Plate.Web.Data;
using Plate.Web.Features.Body;
using Plate.Web.Features.Profile;

namespace Plate.Web.Features.Training;

/// <param name="ByExercise">By the id of the exercise in the workout.</param>
public record WorkoutKcal(int Kcal, IReadOnlyDictionary<int, int> ByExercise);

/// <summary>
/// The energy burned in finished workouts (SPEC 14.8). It is calculated when shown and not stored: it follows from the
/// workout's length, what was logged in it and the weight measured by then.
/// </summary>
public class WorkoutEnergy(AppDbContext db, BodyweightService bodyweights, ProfileService profiles)
{
    /// <summary>By workout. Without the ones still in progress, and empty for a person who was never weighed.</summary>
    public async Task<IReadOnlyDictionary<int, WorkoutKcal>> ForAsync(IReadOnlyCollection<int> sessionIds, CancellationToken ct)
    {
        var result = new Dictionary<int, WorkoutKcal>();
        var weighIns = sessionIds.Count == 0 ? [] : await bodyweights.WeighInsAsync(ct);
        if (weighIns.Count == 0)
        {
            return result;
        }

        var zone = (await profiles.GetAsync(ct)).TimeZoneId;
        var workouts = await db.Sessions.AsNoTracking()
            .Where(s => sessionIds.Contains(s.Id) && s.EndedAt != null)
            .Select(s => new
            {
                s.Id,
                s.StartedAt,
                s.EndedAt,
                Exercises = s.Exercises.Select(e => new { e.Id, e.Exercise.Category, e.Exercise.Met, Sets = e.Sets.Count, Seconds = e.Sets.Sum(x => x.DurationSeconds) ?? 0 }).ToList(),
            })
            .ToListAsync(ct);
        foreach (var workout in workouts)
        {
            // The last weight measured by that day, so a workout keeps its figure when the weight changes later. The first
            // workouts can be from before the first weigh-in; that one is the closest there is.
            var day = UserClock.Today(workout.StartedAt, zone);
            var weighIn = weighIns.LastOrDefault(w => w.Date <= day) ?? weighIns[0];
            var burned = EnergyBurned.Of(weighIn.WeightKg, workout.EndedAt!.Value - workout.StartedAt,
                workout.Exercises.Select(e => new DoneExercise(e.Category, e.Met, e.Sets, e.Seconds)).ToList());
            result[workout.Id] = new WorkoutKcal(burned.Kcal, workout.Exercises.Zip(burned.PerExercise).ToDictionary(x => x.First.Id, x => x.Second));
        }

        return result;
    }

    /// <summary>The same workouts with their <see cref="HistoryItem.BurnedKcal"/>.</summary>
    public async Task<List<HistoryItem>> WithKcalAsync(IEnumerable<HistoryItem> workouts, CancellationToken ct)
    {
        var list = workouts.ToList();
        var burned = await ForAsync(list.Select(w => w.Id).ToList(), ct);
        return list.Select(w => w with { BurnedKcal = burned.GetValueOrDefault(w.Id)?.Kcal }).ToList();
    }
}
