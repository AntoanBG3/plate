using Microsoft.EntityFrameworkCore;
using Plate.Core.Domain;
using Plate.Core.Nutrition;
using Plate.Web.Data;
using Plate.Web.Features.Feedback;

namespace Plate.Web.Features.Admin;

/// <summary>
/// Which suggested foods people swap for which, from the saved parses of every account (SPEC 12, Food). Reads ignore the user
/// filters, so this is only for controllers under the admin policy and the CLI.
/// </summary>
public class SwapAdmin(AppDbContext db, TimeProvider time)
{
    public const int Days = 90;

    public Task<List<SwappedFoods>> ListAsync(CancellationToken ct) => ListAsync(time.GetUtcNow().AddDays(-Days), ct);

    public async Task<List<SwappedFoods>> ListAsync(DateTimeOffset since, CancellationToken ct)
    {
        var runs = await db.ParseRuns.IgnoreQueryFilters().AsNoTracking()
            .Where(r => r.CreatedAt >= since && r.Saved != null && (r.Corrections & ParseCorrection.MatchChanged) != 0)
            .Select(r => new { r.Id, r.UserId, r.CreatedAt, r.Resolved, r.Saved, r.FromPhoto })
            .ToListAsync(ct);
        var items = runs.SelectMany(r => (FeedbackJson.Read<List<ResolvedRow>>(r.Resolved) ?? [])
            .Zip(FeedbackJson.Read<List<SavedRow>>(r.Saved) ?? [], (suggested, saved) => (Run: r, Suggested: suggested, Saved: saved))).ToList();

        var ids = items.SelectMany(i => new[] { i.Suggested.FoodItemId, i.Saved.FoodItemId }).OfType<int>().Distinct().ToList();
        var names = await db.FoodItems.IgnoreQueryFilters().Where(f => ids.Contains(f.Id)).ToDictionaryAsync(f => f.Id, f => f.Name, ct);
        // A food removed since keeps the name it was suggested or saved under.
        string? Name(int? id, string? then) => id is { } known ? names.GetValueOrDefault(known) ?? then : null;

        var swaps = new List<FoodSwap>();
        foreach (var (run, s, saved) in items)
        {
            var before = new SwapFood(s.FoodItemId, Name(s.FoodItemId, s.MatchedName), s.Per100);
            var after = new SwapFood(saved.FoodItemId, Name(saved.FoodItemId, saved.Description), saved.Per100);
            var choseState = s.Choice is { } choice && saved.FoodItemId == choice.Other.Id && s.FoodItemId != choice.Other.Id;
            if (FoodSwaps.IsSwap(new SavedItemOutcome(saved.Corrections, true, choseState), before, after))
            {
                swaps.Add(new FoodSwap(run.Id, run.UserId, run.CreatedAt, s.Typed ?? s.Description, before, after, run.FromPhoto));
            }
        }

        return FoodSwaps.Group(swaps);
    }

    /// <summary>The names of the accounts, for the meals of a pair.</summary>
    public Task<Dictionary<string, string>> PeopleAsync(SwappedFoods pair, CancellationToken ct)
    {
        var ids = pair.Swaps.Select(s => s.UserId).Distinct().ToList();
        return db.Profiles.IgnoreQueryFilters().Where(p => ids.Contains(p.UserId)).ToDictionaryAsync(p => p.UserId, p => p.DisplayName, ct);
    }
}
