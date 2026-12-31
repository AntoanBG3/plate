using System.Text.RegularExpressions;
using Plate.Core.Domain;
using Plate.Core.Nutrition;
using Plate.Web.Data;
using Microsoft.EntityFrameworkCore;

namespace Plate.Web.Features.Food;

/// <summary>
/// What this account did last time (SPEC 5.10): the amount per food, and which food it means by typed words (6.1).
/// Reads go through the owner query filters, so another account's entries and usual foods are never seen.
/// </summary>
public partial class RepeatLoggingService(AppDbContext db, ICurrentUser currentUser, TimeProvider time, ILogger<RepeatLoggingService> log)
{
    /// <summary>The last amount for each food that has one; foods without one are left out.</summary>
    public async Task<Dictionary<int, decimal>> LastAmountsAsync(IReadOnlyCollection<int> foodItemIds, CancellationToken ct)
    {
        if (foodItemIds.Count == 0)
        {
            return [];
        }

        var now = time.GetUtcNow();
        var since = now - LastAmount.Window;
        var ids = foodItemIds.Distinct().ToList();
        var rows = await db.FoodLog
            .Where(e => e.FoodItemId != null && ids.Contains(e.FoodItemId.Value) && e.CreatedAt >= since && e.CreatedAt < now && e.Grams > 0)
            .Select(e => new { Id = e.FoodItemId!.Value, e.Grams, e.CreatedAt })
            .ToListAsync(ct);

        var result = new Dictionary<int, decimal>();
        foreach (var food in rows.GroupBy(r => r.Id))
        {
            if (LastAmount.Pick(food.Select(r => new AmountUse(r.Grams, r.CreatedAt)), now) is { } grams)
            {
                result[food.Key] = grams;
            }
        }

        return result;
    }

    /// <summary>
    /// The last amount logged for each AI-estimate phrase (5.10 key) within the last-amount window.
    /// Reads the account's own unlinked food log entries through the owner and soft-delete query filters.
    /// </summary>
    public async Task<Dictionary<string, (decimal Grams, bool Millilitres)>> LastEstimateAmountsAsync(IReadOnlyCollection<string> phrases, CancellationToken ct)
    {
        if (phrases.Count == 0)
        {
            return [];
        }

        var wanted = phrases.ToHashSet(StringComparer.Ordinal);
        var now = time.GetUtcNow();
        var since = now - LastAmount.Window;
        var rows = await db.FoodLog
            .Where(e => e.FoodItemId == null && e.CreatedAt >= since && e.CreatedAt < now && e.Grams > 0)
            .Select(e => new { e.Description, e.Grams, e.Unit, e.CreatedAt })
            .ToListAsync(ct);

        var result = new Dictionary<string, (decimal Grams, bool Millilitres)>(StringComparer.Ordinal);
        foreach (var group in rows
            .Select(r => (Key: UsualFoods.Key(r.Description), Row: r))
            .Where(x => x.Key is not null && wanted.Contains(x.Key))
            .GroupBy(x => x.Key!, StringComparer.Ordinal))
        {
            if (LastAmount.Pick(group.Select(x => new AmountUse(x.Row.Grams, x.Row.CreatedAt)), now) is { } grams)
            {
                var latest = group.OrderByDescending(x => x.Row.CreatedAt).First().Row;
                result[group.Key] = (grams, latest.Unit == FoodUnit.Millilitres);
            }
        }

        return result;
    }

    /// <summary>
    /// The food this account means by each item's words (SPEC 6.1 step 1), by item index: its <c>NameOriginal</c> key, else
    /// its <c>NameEn</c> key. A row whose food the account can no longer see, or whose raw or cooked state contradicts the
    /// item's, is skipped.
    /// </summary>
    public async Task<Dictionary<int, FoodMatch>> UsualMatchesAsync(IReadOnlyList<ParsedFoodItem> items, CancellationToken ct)
    {
        var keys = items.Select(i => new[] { UsualFoods.Key(i.NameOriginal), UsualFoods.Key(i.NameEn) }).ToList();
        var all = keys.SelectMany(k => k).OfType<string>().Distinct().ToList();
        if (all.Count == 0)
        {
            return [];
        }

        var byPhrase = await UsualFoodIdsAsync(all, ct);
        var ids = byPhrase.Values.Distinct().ToList();
        var foods = await db.FoodItems.Where(f => ids.Contains(f.Id)).ToDictionaryAsync(f => f.Id, ct); // own or shared only

        var result = new Dictionary<int, FoodMatch>();
        for (var n = 0; n < items.Count; n++)
        {
            foreach (var key in keys[n])
            {
                if (key is not null && byPhrase.TryGetValue(key, out var id) && foods.TryGetValue(id, out var food) && !Contradicts(items[n], food))
                {
                    result[n] = Match(food);
                    break;
                }
            }
        }

        return result;
    }

    /// <summary>The food remembered for each of these phrases (5.10 keys) that has one.</summary>
    protected virtual Task<Dictionary<string, int>> UsualFoodIdsAsync(IReadOnlyCollection<string> phrases, CancellationToken ct) =>
        db.UsualFoods.Where(u => phrases.Contains(u.Phrase)).ToDictionaryAsync(u => u.Phrase, u => u.FoodItemId, ct);

    /// <summary>
    /// Remembers which food the account saved for its words (SPEC 6.1, usual foods): the latest save wins. Recording
    /// never gets in the way of logging food, so a failure is logged and dropped.
    /// </summary>
    public async Task RememberAsync(IReadOnlyList<(string Typed, int FoodItemId)> saved, CancellationToken ct)
    {
        var keyed = saved
            .Select(s => (Key: UsualFoods.Key(s.Typed), s.FoodItemId))
            .Where(s => s.Key is not null)
            .GroupBy(s => s.Key!)
            .Select(g => (Key: g.Key, g.Last().FoodItemId))
            .ToList();
        if (keyed.Count == 0)
        {
            return;
        }

        var transaction = db.Database.CurrentTransaction;
        if (transaction is not null) await transaction.CreateSavepointAsync("RememberUsualFoods", ct);
        try
        {
            var ids = keyed.Select(k => k.FoodItemId).Distinct().ToList();
            var visible = (await db.FoodItems.Where(f => ids.Contains(f.Id)).Select(f => f.Id).ToListAsync(ct)).ToHashSet();
            var phrases = keyed.Select(k => k.Key).ToList();
            var existing = await db.UsualFoods.Where(u => phrases.Contains(u.Phrase)).ToDictionaryAsync(u => u.Phrase, ct);
            var now = time.GetUtcNow();
            foreach (var (key, foodItemId) in keyed.Where(k => visible.Contains(k.FoodItemId)))
            {
                if (existing.TryGetValue(key, out var row))
                {
                    row.FoodItemId = foodItemId;
                    row.LastUsedAt = now;
                }
                else
                {
                    db.UsualFoods.Add(new UsualFood { UserId = currentUser.UserId!, Phrase = key, FoodItemId = foodItemId, LastUsedAt = now });
                }
            }

            await db.SaveChangesAsync(ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            if (transaction is not null) await transaction.RollbackToSavepointAsync("RememberUsualFoods", CancellationToken.None);
            // Two confirms at once can both insert the same words, or the database can fail; the food is already logged,
            // so this only loses the memory. Detaching keeps a later save in the same request from retrying the rows.
            log.LogWarning(ex, "Could not remember usual foods.");
            foreach (var entry in db.ChangeTracker.Entries<UsualFood>().ToList())
            {
                entry.State = EntityState.Detached;
            }
        }
    }

    /// <summary>
    /// The item explicitly states raw and the food is cooked, or the other way round: "пилешко филе на скара" is not the
    /// raw fillet confirmed for "пилешко филе". For meats and staples, the parser's unstated default (raw for meat,
    /// cooked or dry for staples) never blocks a remembered cooked/raw choice.
    /// </summary>
    internal static bool Contradicts(ParsedFoodItem item, FoodItem food) =>
        Contradicts(item, food.Name, food.NameBg, food.KcalPer100g, food.Source == FoodSource.Recipe || food.Category == FoodCategory.Dishes);

    internal static bool Contradicts(ParsedFoodItem item, FoodMatch food) =>
        Contradicts(item, food.Name, food.NameBg, food.KcalPer100g, food.Source == nameof(FoodSource.Recipe) || food.Category == nameof(FoodCategory.Dishes));

    /// <param name="dish">A recipe or a dish. It is eaten as it is, so only a word in its name says that it is raw, not the meat or staple in it.</param>
    private static bool Contradicts(ParsedFoodItem item, string name, string? nameBg, decimal kcal, bool dish)
    {
        dish |= ServedWith().IsMatch(name) || nameBg is not null && ServedWith().IsMatch(nameBg);
        var typed = item.NameOriginal + " " + item.Preparation;
        var staple = FoodStates.Staple(item.NameEn) ?? FoodStates.Staple(item.NameOriginal);
        var meat = staple is null ? FoodStates.Meat(item.NameEn) ?? FoodStates.Meat(item.NameOriginal) : null;

        FoodState itemState;
        if (staple is not null)
        {
            itemState = FoodStates.Stated(typed) || FoodStates.SaysDry(item.NameEn)
                ? FoodStates.StatedState(typed, item.NameEn)
                : FoodState.NotApplicable;
        }
        else if (meat is not null)
        {
            itemState = item.State == FoodState.Raw && !FoodStates.StatesRaw(typed)
                ? FoodState.NotApplicable
                : item.State;
        }
        else
        {
            itemState = item.State;
        }

        var foodState = dish ? FoodStates.FromName(name, nameBg)
            : staple is not null && (FoodStates.Staple(name) == staple || FoodStates.Staple(nameBg) == staple)
            ? FoodStates.OfStaple(name, nameBg, kcal)
            : meat is not null && (FoodStates.Meat(name) == meat || FoodStates.Meat(nameBg) == meat)
                ? FoodStates.OfMeat(name, nameBg)
                : FoodStates.FromName(name, nameBg);

        return (itemState, foodState) is (FoodState.Raw, FoodState.Cooked) or (FoodState.Cooked, FoodState.Raw);
    }

    // "Пилешко филе със сметана" is a dish; with its skin, its bone or its fat it is still the raw cut.
    [GeneratedRegex(@"\s(?:with|с|със)\s+(?!\d|skin|bone|fat|кожа|кост|мазнин)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ServedWith();

    private FoodMatch Match(FoodItem f) =>
        new(f.Id, f.Name, f.NameBg, f.Brand, f.KcalPer100g, f.ProteinPer100g, f.CarbsPer100g, f.FatPer100g, f.FiberPer100g, f.SaturatedFatPer100g,
            f.DefaultServingGrams, Own: f.OwnerUserId is not null, ByOther: FoodItemService.AddedByAnother(f, currentUser.UserId), Score: 1,
            f.PieceGrams, f.PackGrams, f.ValuesEstimated, f.Unit == FoodUnit.Millilitres, Category: f.Category?.ToString());
}
