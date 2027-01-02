using Plate.Core.Text;
using Plate.Core.Domain;
using Plate.Core.Nutrition;
using Plate.Web.Data;
using Plate.Web.Features.Undo;
using Plate.Web.Features.Counting;
using Microsoft.EntityFrameworkCore;

namespace Plate.Web.Features.Food;

public record NewEntry(DateOnly Date, Meal Meal, string Description, decimal Grams, Per100g Per100, int? FoodItemId, EntrySource Source, string? AiModel = null, string? MatchModel = null, int? ParseRunId = null, string? Status = null, FoodUnit Unit = FoodUnit.Grams, int? ParseItemIndex = null);

/// <summary>A frequently logged food for one-tap re-logging.</summary>
public record RecentFood(string Description, int? FoodItemId, decimal LastGrams, Per100g Per100, int Times, FoodUnit Unit = FoodUnit.Grams);

/// <summary>The This week card: averages and the targets they are judged against.</summary>
public record WeekCard(WeekSummary Week, MacroTarget Targets, int? TargetKcal);

/// <summary>A logged meal that can be copied to another day.</summary>
public record MealToCopy(DateOnly Date, Meal Meal, IReadOnlyList<string> Foods, decimal Kcal);

public record DayLog(DateOnly Date, IReadOnlyList<FoodLogEntry> Entries, Totals Totals)
{
    public IEnumerable<FoodLogEntry> For(Meal meal) => Entries.Where(e => e.Meal == meal);

    /// <summary>Fiber and saturated fat with how much of each is known (SPEC 5.8).</summary>
    public DayQuality Quality { get; } = DayQuality.Of(Entries);

    public Totals TotalsFor(Meal meal) =>
        For(meal).Aggregate(Totals.Zero, (t, e) => t.Add(FoodMath.TotalsOf(e)));
}

/// <summary>An entry and the meal it was in before a move.</summary>
public record MovedEntry(int Id, Meal Before);

public class FoodLogService(AppDbContext db, ICurrentUser currentUser, TimeProvider time, DailyTotals totals)
{
    public Task<FoodDay?> NoteAsync(DateOnly date, CancellationToken ct) =>
        db.FoodDays.AsNoTracking().SingleOrDefaultAsync(d => d.Date == date, ct);

    /// <returns>Whether the day started or stopped counting.</returns>
    public async Task<bool> SaveDayAsync(DateOnly date, string? note, bool incomplete, CancellationToken ct)
    {
        await FoodDays.EnsureNotFutureAsync(db, time, date, ct);
        var user = currentUser.UserId ?? throw new InvalidOperationException("No signed-in user.");
        var text = note?.ReplaceLineEndings(" ").Trim();
        if (text?.Length > FoodDay.MaxNoteLength)
            throw new ValidationException(new LocalText("Notes can be at most {0} characters.", FoodDay.MaxNoteLength));
        var changed = incomplete != await db.FoodDays.AnyAsync(d => d.Date == date && d.Incomplete, ct);
        if (string.IsNullOrEmpty(text) && !incomplete)
        {
            await db.FoodDays.Where(d => d.Date == date).ExecuteDeleteAsync(ct);
            return changed;
        }

        await db.Database.ExecuteSqlAsync($"""
            INSERT INTO "FoodDays" ("UserId", "Date", "Note", "Incomplete") VALUES ({user}, {date}, {text}, {incomplete})
            ON CONFLICT ("UserId", "Date") DO UPDATE SET "Note" = EXCLUDED."Note", "Incomplete" = EXCLUDED."Incomplete"
            """, ct);
        return changed;
    }

    public async Task<DayLog> DayAsync(DateOnly date, CancellationToken ct)
    {
        var entries = await db.FoodLog
            .AsNoTracking()
            .Include(e => e.FoodItem) // its name says raw or cooked for entries without a saved status
            .Where(e => e.Date == date)
            .OrderBy(e => e.CreatedAt).ThenBy(e => e.Id)
            .ToListAsync(ct);
        var totals = entries.Aggregate(Totals.Zero, (t, e) => t.Add(FoodMath.TotalsOf(e)));
        return new DayLog(date, entries, totals);
    }

    /// <summary>Each logged day of the week before <paramref name="today"/>, for the weekly averages (SPEC 5.8).</summary>
    public Task<List<DaySummary>> WeekBeforeAsync(DateOnly today, CancellationToken ct) =>
        DaysBetweenAsync(today.AddDays(-WeeklyNutrition.Days), today, ct);

    /// <summary>Each logged day from <paramref name="from"/> up to, not including, <paramref name="until"/>.</summary>
    public async Task<List<DaySummary>> DaysBetweenAsync(DateOnly from, DateOnly until, CancellationToken ct)
    {
        var entries = await db.CompleteFoodLog().AsNoTracking().Where(e => e.Date >= from && e.Date < until).ToListAsync(ct);
        return entries
            .GroupBy(e => e.Date)
            .Select(g => new DaySummary(g.Key, g.Aggregate(Totals.Zero, (t, e) => t.Add(FoodMath.TotalsOf(e))), DayQuality.Of(g.ToList())))
            .ToList();
    }

    /// <summary>The weekly averages against today's targets; null without targets or with too few logged days.</summary>
    public async Task<WeekCard?> WeekCardAsync(DateOnly today, DailyTargets targets, CancellationToken ct) =>
        targets.Macros is { } macros && WeeklyNutrition.Calculate(await WeekBeforeAsync(today, ct), macros, today, targets.Kcal) is { } week
            ? new WeekCard(week, macros, targets.Kcal)
            : null;

    public async Task<FoodLogEntry> GetAsync(int id, CancellationToken ct) =>
        await db.FoodLog.SingleOrDefaultAsync(e => e.Id == id, ct) ?? throw new NotFoundException();

    /// <summary>Replace a logged dish using the current recipe in the food receipt transaction.</summary>
    public async Task<(DateOnly Date, Meal Meal)> SplitAsync(int id, RecipeService recipes, Guid group, CancellationToken ct)
    {
        var entry = await db.FoodLog.AsNoTracking().SingleOrDefaultAsync(e => e.Id == id, ct) ?? throw new NotFoundException();
        var recipe = await recipes.GetAsync(entry.FoodItemId ?? throw new NotFoundException(), ct);
        var grams = RecipeMath.Split(recipe.Items.Select(i => i.Grams).ToArray(), recipe.YieldGrams, entry.Grams);
        var ingredients = recipe.Items.Select((item, index) => new NewEntry(entry.Date, entry.Meal, item.Description,
            grams[index], item.Per100, item.FoodItemId, EntrySource.Recent)).ToList();

        // A second tab may be splitting the same entry under a different request ID.
        var now = time.GetUtcNow();
        var claimed = await db.FoodLog.Where(e => e.Id == id && e.FoodItemId == entry.FoodItemId && e.Grams == entry.Grams
                && e.Date == entry.Date && e.Meal == entry.Meal)
            .ExecuteUpdateAsync(p => p.SetProperty(e => e.DeletedAt, now).SetProperty(e => e.UndoGroup, group), ct);
        if (claimed == 0) throw new NotFoundException();
        await AddAsync(ingredients, ct, splitOrigin: group);
        return (entry.Date, entry.Meal);
    }

    /// <summary>Saves several entries at once, or none if any is invalid.</summary>
    /// <param name="feature">How they were logged, for the daily totals, when the entries' source doesn't say.</param>
    /// <returns>The ids of the new entries, in the order given.</returns>
    public async Task<IReadOnlyList<int>> AddAsync(IReadOnlyList<NewEntry> entries, CancellationToken ct, string? feature = null, Guid? splitOrigin = null)
    {
        var added = new List<FoodLogEntry>(entries.Count);
        var userId = currentUser.UserId ?? throw new InvalidOperationException("No signed-in user.");
        foreach (var date in entries.Select(e => e.Date).Distinct())
        {
            await FoodDays.EnsureNotFutureAsync(db, time, date, ct);
        }

        foreach (var e in entries)
        {
            if (FoodMath.Validate(e.Grams, e.Per100) is { } error)
            {
                throw new ValidationException(new LocalText("{0}: {1}", e.Description, error));
            }

            var unit = e.Unit;
            if (e.FoodItemId is { } id)
            {
                var foodUnit = await db.FoodItems.Where(f => f.Id == id).Select(f => (FoodUnit?)f.Unit).SingleOrDefaultAsync(ct)
                    ?? throw new ValidationException(new LocalText("{0} was deleted from your foods. Take it out or choose another food.", e.Description));
                unit = UnitFor(foodUnit, e.Unit);
            }

            var grams = Math.Round(e.Grams, 1, MidpointRounding.AwayFromZero);
            var totals = FoodMath.For(e.Per100, grams);
            added.Add(new FoodLogEntry
            {
                UserId = userId,
                Date = e.Date,
                Meal = e.Meal,
                Description = CleanDescription(e.Description),
                Grams = grams,
                Unit = unit,
                Kcal = totals.Kcal,
                ProteinG = totals.ProteinG,
                CarbsG = totals.CarbsG,
                FatG = totals.FatG,
                FiberG = totals.FiberG,
                SaturatedFatG = totals.SaturatedFatG,
                FoodItemId = e.FoodItemId,
                Source = e.Source,
                SplitOrigin = splitOrigin,
                AiModel = e.AiModel,
                MatchModel = e.MatchModel is { Length: > 100 } m ? m[..100] : e.MatchModel,
                ParseRunId = e.ParseRunId,
                ParseItemIndex = e.ParseItemIndex,
                Status = CleanStatus(e.Status),
                CreatedAt = time.GetUtcNow(),
            });
        }

        db.FoodLog.AddRange(added);
        await db.SaveChangesAsync(ct);
        if (entries.Count > 0)
        {
            // Once per save, however many foods were in it.
            totals.CountFeature(feature ?? FoodFeatures.For(entries[0].Source));
        }

        return added.Select(e => e.Id).ToList();
    }

    /// <summary>Logs calories and macros typed directly, with no food item and no grams.</summary>
    public async Task AddQuickAsync(DateOnly date, Meal meal, string description, decimal kcal, decimal protein, decimal carbs, decimal fat, decimal? fiber, decimal? saturatedFat, CancellationToken ct)
    {
        var userId = currentUser.UserId ?? throw new InvalidOperationException("No signed-in user.");
        await FoodDays.EnsureNotFutureAsync(db, time, date, ct);
        if (FoodMath.ValidateQuick(kcal, protein, carbs, fat, fiber, saturatedFat) is { } error)
        {
            throw new ValidationException(error);
        }

        db.FoodLog.Add(new FoodLogEntry
        {
            UserId = userId,
            Date = date,
            Meal = meal,
            Description = CleanQuickName(description),
            Grams = 0,
            Kcal = Math.Round(kcal, 1),
            ProteinG = Math.Round(protein, 1),
            CarbsG = Math.Round(carbs, 1),
            FatG = Math.Round(fat, 1),
            FiberG = Round(fiber),
            SaturatedFatG = Round(saturatedFat),
            Source = EntrySource.Quick,
            CreatedAt = time.GetUtcNow(),
        });
        await db.SaveChangesAsync(ct);
        totals.CountFeature(FoodFeatures.Quick);
    }

    /// <summary>Changes a quick entry's name, meal and numbers. Quick entries have no amount to scale.</summary>
    public async Task<(DateOnly Date, Meal PreviousMeal)> UpdateQuickAsync(int id, string description, Meal meal, decimal kcal, decimal protein, decimal carbs, decimal fat, decimal? fiber, decimal? saturatedFat, CancellationToken ct)
    {
        if (!Enum.IsDefined(meal))
        {
            throw new ValidationException("Choose a meal.");
        }

        var entry = await GetAsync(id, ct);
        if (entry.Source != EntrySource.Quick)
        {
            throw new ValidationException("Change this entry's amount instead.");
        }

        if (FoodMath.ValidateQuick(kcal, protein, carbs, fat, fiber, saturatedFat) is { } error)
        {
            throw new ValidationException(error);
        }

        var previous = entry.Meal;
        entry.Description = CleanQuickName(description);
        entry.Meal = meal;
        (entry.Kcal, entry.ProteinG, entry.CarbsG, entry.FatG) = (Math.Round(kcal, 1), Math.Round(protein, 1), Math.Round(carbs, 1), Math.Round(fat, 1));
        (entry.FiberG, entry.SaturatedFatG) = (Round(fiber), Round(saturatedFat));
        await db.SaveChangesAsync(ct);
        return (entry.Date, previous);
    }

    /// <summary>Changes an entry's name, meal or amount; nutrition scales with the new amount.</summary>
    public async Task<(DateOnly Date, Meal PreviousMeal)> UpdateAsync(int id, string description, decimal grams, Meal meal, CancellationToken ct)
    {
        if (!Enum.IsDefined(meal))
        {
            throw new ValidationException("Choose a meal.");
        }

        var entry = await GetAsync(id, ct);
        if (entry.Source == EntrySource.Quick)
        {
            throw new ValidationException("Change a quick entry's calories instead of its amount.");
        }

        if (FoodMath.ValidateGrams(grams) is { } error)
        {
            throw new ValidationException(error);
        }

        grams = Math.Round(grams, 1, MidpointRounding.AwayFromZero);
        if (grams != entry.Grams)
        {
            var totals = FoodMath.TotalsOf(entry);
            if (entry.Grams > 0)
            {
                totals = FoodMath.For(FoodMath.FromRoundedPortion(totals, entry.Grams), grams);
            }
            else if (entry.FoodItemId is { } foodId && await db.FoodItems.SingleOrDefaultAsync(f => f.Id == foodId, ct) is { } food)
            {
                totals = FoodMath.For(food.Per100(), grams);
            }

            entry.Grams = grams;
            (entry.Kcal, entry.ProteinG, entry.CarbsG, entry.FatG) = (totals.Kcal, totals.ProteinG, totals.CarbsG, totals.FatG);
            (entry.FiberG, entry.SaturatedFatG) = (totals.FiberG, totals.SaturatedFatG);
        }

        var previous = entry.Meal;
        entry.Description = CleanDescription(description);
        entry.Meal = meal;
        await db.SaveChangesAsync(ct);
        return (entry.Date, previous);
    }

    /// <summary>
    /// Puts another food on an entry (SPEC 7, Change food on the entry page): the amount, meal and day stay, while the
    /// name, unit and values follow the new food, as if it had been logged from it. The status is cleared, so the
    /// new food's own raw or cooked shows. Returns the food the entry had, for moving the usual food.
    /// </summary>
    public async Task<int?> ChangeFoodAsync(int id, int foodItemId, CancellationToken ct)
    {
        var entry = await GetAsync(id, ct);
        if (entry.Source == EntrySource.Quick)
        {
            throw new ValidationException("A quick entry has no food to change; change its calories instead.");
        }

        // Through the owner filter: the account's own foods and shared ones only.
        var food = await db.FoodItems.SingleOrDefaultAsync(f => f.Id == foodItemId, ct) ?? throw new NotFoundException("Food not found.");
        var per100 = food.Per100();
        if (FoodMath.Validate(entry.Grams, per100) is { } error)
        {
            throw new ValidationException(error);
        }

        var previous = entry.FoodItemId;
        var totals = FoodMath.For(per100, entry.Grams);
        entry.FoodItemId = food.Id;
        entry.Unit = food.Unit;
        entry.Description = CleanDescription(FoodItemService.EntryDescription(Localization.FoodNames.DisplayName(food), food.Brand));
        entry.Status = null;
        (entry.Kcal, entry.ProteinG, entry.CarbsG, entry.FatG) = (totals.Kcal, totals.ProteinG, totals.CarbsG, totals.FatG);
        (entry.FiberG, entry.SaturatedFatG) = (totals.FiberG, totals.SaturatedFatG);
        await db.SaveChangesAsync(ct);
        return previous;
    }

    public async Task<DateOnly> DeleteAsync(int id, CancellationToken ct)
    {
        var entry = await GetAsync(id, ct);
        entry.DeletedAt = time.GetUtcNow();
        await db.SaveChangesAsync(ct);
        return entry.Date;
    }

    /// <summary>
    /// Up to 20 foods from the last 30 days, what the account eats at <paramref name="meal"/> first (SPEC 5.10), each
    /// with the amount used last time.
    /// </summary>
    public async Task<List<RecentFood>> RecentsAsync(DateOnly today, Meal meal, CancellationToken ct)
    {
        var rows = await RecentRowsAsync(today.AddDays(-RecentOrder.Days), ct);
        return await RecentFoodsAsync(rows, RecentOrder.For(rows.Select(r => r.Use), meal, today), ct);
    }

    /// <summary>The account's Recent foods that fit what is left of today's calories (SPEC 5.10). Reads only.</summary>
    public async Task<IReadOnlyList<RecentFood>> FitsNowAsync(DayLog today, int targetKcal, int? targetProteinG, Meal meal, CancellationToken ct)
    {
        // As the page shows it, so a food of 500 kcal fits "500 left".
        var kcalLeft = targetKcal - Math.Round(today.Totals.Kcal);
        if (kcalLeft < FitsNow.MinKcalLeft)
        {
            return [];
        }

        var recents = await RecentsAsync(today.Date, meal, ct);
        bool Logged(RecentFood r) => today.Entries.Any(e => r.FoodItemId is { } id
            ? e.FoodItemId == id
            : e.FoodItemId is null && string.Equals(e.Description, r.Description, StringComparison.OrdinalIgnoreCase));
        var candidates = recents.Select((r, i) =>
        {
            var portion = FoodMath.For(r.Per100, r.LastGrams);
            return new FitCandidate(i, portion.Kcal, portion.ProteinG, Logged(r));
        });
        return FitsNow.Pick(candidates, kcalLeft, (targetProteinG ?? 0) - today.Totals.ProteinG).Select(c => recents[c.Id]).ToList();
    }

    /// <summary>
    /// Foods from this account's log that match one food typed on the Type tab (SPEC 5.10, typed suggestions), drawn like
    /// Recent rows, at the weight typed with it when there is one. Empty for text that isn't one food. Reads only.
    /// </summary>
    public async Task<List<RecentFood>> TypedSuggestionsAsync(string? text, DateOnly today, Meal meal, CancellationToken ct)
    {
        if (TypedSuggestions.Key(text) is not { } key)
        {
            return [];
        }

        var rows = await RecentRowsAsync(today.AddDays(-TypedSuggestions.Days), ct);
        var foodIds = rows.Select(r => r.Use.FoodItemId).OfType<int>().Distinct().ToList();
        var phrases = (await db.UsualFoods.Where(u => foodIds.Contains(u.FoodItemId)).Select(u => new { u.FoodItemId, u.Phrase }).ToListAsync(ct))
            .GroupBy(u => u.FoodItemId)
            .ToDictionary(g => g.Key, g => (IReadOnlyCollection<string>)g.Select(u => u.Phrase).ToList());
        var foods = await RecentFoodsAsync(rows, TypedSuggestions.For(rows.Select(r => r.Use), phrases, key, meal, today), ct);
        return TypedSuggestions.Amount(text) is { } typed ? foods.Select(f => f with { LastGrams = typed }).ToList() : foods;
    }

    private sealed record RecentRow(RecentUse Use, FoodUnit Unit, Totals Totals);

    private async Task<List<RecentRow>> RecentRowsAsync(DateOnly since, CancellationToken ct) =>
        (await db.FoodLog
            .Where(e => e.Date >= since && e.Grams > 0)
            .Select(e => new { e.Id, e.Meal, e.Date, e.CreatedAt, e.Description, e.FoodItemId, e.Grams, e.Unit, e.Kcal, e.ProteinG, e.CarbsG, e.FatG, e.FiberG, e.SaturatedFatG })
            .ToListAsync(ct))
        .Select(r => new RecentRow(new RecentUse(r.Id, r.FoodItemId, r.Description, r.Meal, r.Date, r.CreatedAt, r.Grams), r.Unit,
            new Totals(r.Kcal, r.ProteinG, r.CarbsG, r.FatG, r.FiberG, r.SaturatedFatG)))
        .ToList();

    /// <summary>The rows for the chosen groups, each drawn from its latest entry.</summary>
    private async Task<List<RecentFood>> RecentFoodsAsync(List<RecentRow> rows, IReadOnlyList<RecentGroup> groups, CancellationToken ct)
    {
        var byId = rows.ToDictionary(r => r.Use.EntryId);
        // A recipe and an own food typed in by hand can be edited, so Recent offers their values now, not the ones the last
        // entry was logged with. A shared food corrected since that entry comes with its name and unit too: the entry's may be
        // what was wrong. One that wasn't keeps the entry's, which the account may have put right itself on Check foods.
        var foodIds = groups.Select(g => byId[g.LastEntryId].Use.FoodItemId).OfType<int>().Distinct().ToList();
        var editable = await db.FoodItems
            .Where(f => foodIds.Contains(f.Id) && (f.Source == FoodSource.Recipe || f.Source == FoodSource.Manual || f.Source == FoodSource.OpenFoodFacts))
            .ToDictionaryAsync(f => f.Id, ct);
        var corrected = await SharedFoodService.CorrectedAsync(db, editable.Values.Where(f => f.OwnerUserId is null).ToList(), ct);

        return groups
            .Select(g =>
            {
                var last = byId[g.LastEntryId];
                var use = last.Use;
                if (use.FoodItemId is { } foodId && editable.TryGetValue(foodId, out var food))
                {
                    if (food.OwnerUserId is not null)
                    {
                        return new RecentFood(use.Description, foodId, use.Grams, food.Per100(), g.Times, UnitFor(food.Unit, last.Unit));
                    }

                    if (corrected.TryGetValue(foodId, out var at) && at > use.CreatedAt && !FoodItemService.UnusableBarcodeFood(food))
                    {
                        return new RecentFood(CleanDescription(FoodItemService.EntryDescription(Localization.FoodNames.DisplayName(food), food.Brand)),
                            foodId, use.Grams, food.Per100(), g.Times, food.Unit);
                    }
                }

                return new RecentFood(use.Description, use.FoodItemId, use.Grams,
                    FoodMath.FromRoundedPortion(last.Totals, use.Grams), g.Times, last.Unit);
            })
            .ToList();
    }

    /// <summary>
    /// An entry is counted in its food's unit (SPEC 4): ml for a food from a per-100 ml label. A drink counted in ml
    /// (SPEC 6.1, Liquid) stays in ml on a food stored per 100 g, taking 1 ml as 1 g.
    /// </summary>
    private static FoodUnit UnitFor(FoodUnit food, FoodUnit entry) =>
        food == FoodUnit.Grams && entry == FoodUnit.Millilitres ? FoodUnit.Millilitres : food;

    /// <summary>How many days before the one being filled "Copy from another day" looks for meals to list, and how many it lists.</summary>
    public const int CopyDays = 60, CopyMeals = 10;

    /// <summary>
    /// Meals to copy into <paramref name="meal"/> on <paramref name="to"/>: the latest ones of the same kind, or, for a
    /// chosen day, every meal it has, so last night's dinner can be today's lunch. Never the meal being filled.
    /// </summary>
    public async Task<List<MealToCopy>> MealsToCopyAsync(DateOnly to, Meal meal, DateOnly? from, CancellationToken ct)
    {
        var entries = db.FoodLog.AsNoTracking().Where(e => e.Date != to || e.Meal != meal);
        if (from is { } day)
        {
            entries = entries.Where(e => e.Date == day);
        }
        else
        {
            var since = to.AddDays(-CopyDays);
            entries = entries.Where(e => e.Date >= since && e.Date <= to && e.Meal == meal);
        }

        return (await entries.OrderBy(e => e.CreatedAt).ThenBy(e => e.Id).ToListAsync(ct))
            .GroupBy(e => (e.Date, e.Meal))
            .OrderByDescending(g => g.Key.Date).ThenBy(g => g.Key.Meal)
            .Take(CopyMeals)
            .Select(g => new MealToCopy(g.Key.Date, g.Key.Meal, g.Select(e => e.Description).ToList(), g.Sum(e => e.Kcal)))
            .ToList();
    }

    /// <summary>
    /// Copies one meal's entries from one day to another, into the same meal unless <paramref name="fromMeal"/> names
    /// another. Returns how many were copied; a meal is never copied into itself.
    /// </summary>
    public async Task<int> CopyMealAsync(DateOnly from, DateOnly to, Meal meal, CancellationToken ct, Meal? fromMeal = null)
    {
        await FoodDays.EnsureNotFutureAsync(db, time, to, ct);
        var sourceMeal = fromMeal ?? meal;
        if (from == to && sourceMeal == meal)
        {
            return 0;
        }

        var source = await db.FoodLog.Where(e => e.Date == from && e.Meal == sourceMeal).OrderBy(e => e.CreatedAt).ThenBy(e => e.Id).ToListAsync(ct);
        CopyEntries(source, to, meal);
        await db.SaveChangesAsync(ct);
        if (source.Count > 0)
        {
            totals.CountFeature(FoodFeatures.Recent);
        }

        return source.Count;
    }

    private void CopyEntries(IEnumerable<FoodLogEntry> source, DateOnly to, Meal meal)
    {
        var now = time.GetUtcNow();
        foreach (var e in source)
        {
            db.FoodLog.Add(new FoodLogEntry
            {
                UserId = e.UserId,
                Date = to,
                Meal = meal,
                Description = e.Description,
                Grams = e.Grams,
                Unit = e.Unit,
                Kcal = e.Kcal,
                ProteinG = e.ProteinG,
                CarbsG = e.CarbsG,
                FatG = e.FatG,
                FiberG = e.FiberG,
                SaturatedFatG = e.SaturatedFatG,
                FoodItemId = e.FoodItemId,
                Status = e.Status,
                Source = e.Source == EntrySource.Quick ? EntrySource.Quick : EntrySource.Recent,
                CreatedAt = now,
            });
        }
    }

    /// <summary>Validate the whole selection before changing any entry. The request receipt and writes share a transaction.</summary>
    public async Task<IReadOnlyList<MovedEntry>> ApplySelectionAsync(DateOnly day, IReadOnlyList<int> ids, string operation, DateOnly? date, Meal? meal, Guid group, CancellationToken ct)
    {
        await FoodDays.EnsureNotFutureAsync(db, time, day, ct);
        if (ids.Count == 0 || ids.Distinct().Count() != ids.Count)
            throw new ValidationException("Select one or more entries.");
        // Keep ownership, day and soft-delete checks on the write. A concurrent split can
        // claim an entry between a read and a tracked update. A short write rolls back with the receipt.
        var selected = db.FoodLog.Where(e => e.Date == day && ids.Contains(e.Id));
        if (operation == "delete")
        {
            var now = time.GetUtcNow();
            var deleted = await selected.ExecuteUpdateAsync(p => p.SetProperty(e => e.DeletedAt, now)
                .SetProperty(e => e.UndoGroup, group), ct);
            if (deleted != ids.Count) throw new NotFoundException();
        }
        else
        {
            if (operation is not ("move" or "copy") || date is not { } target || meal is not { } destination || !Enum.IsDefined(destination))
                throw new ValidationException("Choose a day and meal.");
            await FoodDays.EnsureNotFutureAsync(db, time, target, ct);
            if (operation == "copy")
            {
                var entries = await selected.OrderBy(e => e.CreatedAt).ThenBy(e => e.Id).ToListAsync(ct);
                if (entries.Count != ids.Count) throw new NotFoundException();
                CopyEntries(entries, target, destination);
                await db.SaveChangesAsync(ct);
                totals.CountFeature(FoodFeatures.Recent);
            }
            else
            {
                var before = await selected.Select(e => new MovedEntry(e.Id, e.Meal)).ToListAsync(ct);
                var moved = await selected.ExecuteUpdateAsync(p => p.SetProperty(e => e.Date, target)
                    .SetProperty(e => e.Meal, destination), ct);
                if (moved != ids.Count || before.Count != ids.Count) throw new NotFoundException();
                return before;
            }
        }
        return [];
    }

    /// <summary>Undoes an add. An entry that has been moved or deleted since then stays as it is.</summary>
    public Task TakeBackAsync(int id, DateOnly day, Meal meal, CancellationToken ct)
    {
        var now = time.GetUtcNow();
        return db.FoodLog.Where(e => e.Id == id && e.Date == day && e.Meal == meal && e.CreatedAt >= now - UndoService.Window)
            .ExecuteUpdateAsync(p => p.SetProperty(e => e.DeletedAt, now), ct);
    }

    /// <summary>Undoes a move. An entry that has left the place it was moved to since then stays where it is.</summary>
    public async Task MoveBackAsync(DateOnly from, Meal meal, DateOnly day, IReadOnlyList<MovedEntry> entries, CancellationToken ct)
    {
        await FoodDays.EnsureNotFutureAsync(db, time, day, ct);
        if (entries.Any(e => !Enum.IsDefined(e.Before))) throw new ValidationException("Choose a meal.");
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        foreach (var group in entries.GroupBy(e => e.Before, e => e.Id))
        {
            var ids = group.ToList();
            await db.FoodLog.Where(e => ids.Contains(e.Id) && e.Date == from && e.Meal == meal)
                .ExecuteUpdateAsync(p => p.SetProperty(e => e.Date, day).SetProperty(e => e.Meal, group.Key), ct);
        }
        await tx.CommitAsync(ct);
    }

    private static decimal? Round(decimal? value, int decimals = 1) => value is { } v ? Math.Round(v, decimals) : null;

    /// <summary>A short status as the form sent it, or null; anything too long is dropped rather than refused.</summary>
    private static string? CleanStatus(string? status)
    {
        var s = string.Join(' ', (status ?? "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        return s.Length is 0 or > FoodNaming.MaxStatusLength ? null : s;
    }

    /// <summary>A trimmed name without a leading amount ("150 g rice" is "rice"; the grams are stored apart).</summary>
    private static string CleanDescription(string? description)
    {
        // The Check foods name field is a growing text area; a line break typed into it is a space.
        var d = FoodText.StripAmount(string.Join(' ', (description ?? "").Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)));
        if (d.Length is 0 or > 200)
        {
            throw new ValidationException("Description must be 1 to 200 characters.");
        }

        return d;
    }

    /// <summary>A quick entry's name may be left empty; it then reads "Quick add" in the reader's language.</summary>
    private static string CleanQuickName(string? description)
    {
        var d = description?.Trim() ?? "";
        if (d.Length > 200)
        {
            throw new ValidationException("Description must be 1 to 200 characters.");
        }

        return d;
    }
}
