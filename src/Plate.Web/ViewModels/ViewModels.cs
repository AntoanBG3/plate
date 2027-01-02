using Plate.Core.Domain;
using Plate.Core.Training;
using Plate.Web.Features.Analytics;
using Plate.Web.Features.Training;

namespace Plate.Web.ViewModels;

public record LoginViewModel(string? Email, string? ReturnUrl, string? Error);

public enum TokenPageState
{
    Form,
    Invalid,
    SignedIn,
}

public record JoinViewModel(string Token, TokenPageState State, Language Language, string? Name = null, string? Email = null, IReadOnlyList<string>? Errors = null);

public record ResetViewModel(string Token, TokenPageState State, Language Language, string? Email = null, IReadOnlyList<string>? Errors = null);

public record TodayViewModel(
    string DisplayName,
    DateOnly Today,
    BodyweightEntry? TodayWeight,
    BodyweightEntry? LatestWeight,
    WorkoutSession? ActiveSession,
    WorkoutTemplate? NextTemplate,
    Plate.Core.Nutrition.Totals Eaten,
    Plate.Web.Features.Food.DailyTargets Targets,
    IReadOnlyList<Plate.Core.Nutrition.TrendPoint> RecentWeights,
    Plate.Core.Nutrition.DayQuality Quality,
    IReadOnlyList<Plate.Core.Nutrition.CutCheckIn> CutChecks,
    DateOnly? DietBreakUntil,
    Plate.Web.Features.Summary.WeeklySummaryState Weekly,
    IReadOnlyList<Plate.Web.Features.Training.HistoryItem>? DoneToday = null,
    Plate.Core.Analysis.Recommendation? Advice = null,
    bool SuggestWorkouts = true,
    int NextMinutes = 0)
{
    /// <summary>A workout in progress or finished today shows also when the account has workouts hidden.</summary>
    public bool ShowWorkouts => SuggestWorkouts || ActiveSession is not null || DoneToday is { Count: > 0 };
}

/// <param name="Profile">Its default sets and rest fill the templates' empty fields in their length.</param>
public record TrainViewModel(WorkoutSession? ActiveSession, IReadOnlyList<WorkoutTemplate> Templates, UserProfile Profile);

/// <summary>The form for one of the account's own foods: a new one when <paramref name="Id"/> is null.</summary>
/// <param name="Shared">Other accounts use it too: a change counts for all of them, and it is unshared instead of deleted.</param>
/// <param name="CopyOf">The shared food a new one is filled in from ("Fix it for me only").</param>
public record OwnFoodViewModel(int? Id, Plate.Web.Features.Food.OwnFoodInput Food, bool Shared = false, int? CopyOf = null);

/// <summary>The form for a measurement: a new one when <paramref name="Id"/> is null.</summary>
/// <param name="Todays">For a new one, the measurement today already has, or null.</param>
public record MeasurementViewModel(int? Id, DateOnly Date, decimal? WeightKg, decimal? WaistCm, DateOnly Today, BodyweightEntry? Todays = null);

public record StarterPlansViewModel(IReadOnlyList<StarterPlan> Plans, string RecommendedId);

/// <summary>One row in an exercise card: a logged set, or an empty row to fill in, pre-filled from the suggestion when there is one.</summary>
/// <param name="Number">The working set's position in its card; rows sent alone get theirs from session.js.</param>
/// <param name="Carried">The target is the last set logged, not a suggestion, so a newer logged set replaces it.</param>
/// <param name="Last">The same set last time ("77.5 × 10"), for the Last column; session.js fills rows sent alone.</param>
public record SetRowViewModel(int SessionExerciseId, bool IsWarmup, SetEntry? Logged, Guid ClientId, SetTarget? Target = null, int? Number = null, bool Carried = false, string? Last = null, bool Timed = false, bool Unilateral = false, int? CarriedRight = null, int? Rung = null)
{
    public static SetRowViewModel Blank(int sessionExerciseId, bool isWarmup, SetTarget? target = null, bool timed = false, bool unilateral = false) =>
        new(sessionExerciseId, isWarmup, null, Guid.NewGuid(), target, Timed: timed, Unilateral: unilateral);

    /// <summary>The warm-up rows still to log: the ramp's rungs left, then empty ones.</summary>
    public static IEnumerable<SetRowViewModel> BlankWarmups(SessionExercise exercise, IReadOnlyList<SetTarget> ramp)
    {
        var rungs = WarmupRamp.Left(ramp, exercise);
        return Enumerable.Range(0, Math.Max(0, exercise.WarmupSlots - exercise.Sets.Count(s => s.IsWarmup)))
            .Select(i => rungs.ElementAtOrDefault(i))
            .Select(rung => Blank(exercise.Id, true, rung?.Target, exercise.IsTimed, exercise.IsUnilateral) with { Rung = rung?.Index });
    }

    public static SetRowViewModel For(SetEntry set) => new(set.SessionExerciseId, set.IsWarmup, set, set.ClientId, Timed: set.Seconds is not null, Unilateral: set.SessionExercise?.IsUnilateral == true || set.RepsRight != null);

    /// <summary>
    /// The row for a set the phone sent. Blank when that set was deleted meanwhile, or its exercise removed, so a retry
    /// from the offline queue doesn't put it back on screen.
    /// </summary>
    public static SetRowViewModel AfterLog(SetEntry set) =>
        set.DeletedAt is null && set.SessionExercise?.DeletedAt is null ? For(set) : Blank(set.SessionExerciseId, set.IsWarmup, timed: set.Seconds is not null, unilateral: set.SessionExercise?.IsUnilateral == true);
}

/// <summary>One result inside a batched set log response (<c>POST /train/sets/batch</c>).</summary>
public record SetBatchRowViewModel(Guid ClientId, int Status, SetRowViewModel? Row, string? Error);

/// <param name="LastTime">The previous session's working sets per session exercise, for the "Last time" line.</param>
/// <param name="RampPlatesKg">The plates a warm-up ramp can be made of; null when ramps are off.</param>
public record SessionViewModel(
    WorkoutSession Session,
    IReadOnlyDictionary<int, ProgressionSuggestion?> Suggestions,
    IReadOnlyDictionary<int, UserExerciseSettings> Settings,
    decimal ProfileBarKg,
    IReadOnlyDictionary<int, IReadOnlyList<LoggedSet>> LastTime,
    string? LastWorkoutNote = null,
    bool RestAlerts = false,
    bool TrackRpe = false,
    IReadOnlyCollection<decimal>? RampPlatesKg = null)
{
    /// <summary>The RPE column: while it is on in Settings, and in a finished workout that has ratings.</summary>
    public bool ShowRpe => TrackRpe || (!Session.IsActive && Session.Exercises.Any(e => e.Sets.Any(s => s.Rpe is not null)));

    /// <summary>Contiguous superset blocks and standalone exercises in session order (SPEC section 7).</summary>
    public IReadOnlyList<SupersetBlock<SessionExercise>> Blocks() =>
        SupersetRules.Group(Session.Exercises.OrderBy(e => e.SortOrder).ToList(), e => e.SupersetGroup);

    /// <summary>Index in <see cref="Blocks"/> of the block shown open in an active session, or -1 when all are done.</summary>
    public int OpenBlockIndex(IReadOnlyList<SupersetBlock<SessionExercise>> blocks, string? focus)
    {
        int? focusedId = focus is { } f && f.StartsWith("ex-", StringComparison.Ordinal) && int.TryParse(f[3..], out var id) ? id : null;
        var slotBlocks = blocks
            .Select(b => new SupersetBlock<SessionSlot>(
                b.Group,
                b.Items.Select(e => new SessionSlot(
                    e.Id,
                    b.Group,
                    e.WorkingSets,
                    e.Sets.Count(s => !s.IsWarmup),
                    e.WarmupSlots,
                    e.Sets.Count(s => s.IsWarmup),
                    e.RestSeconds)).ToList()))
            .ToList();
        return SupersetRules.OpenBlockIndex(slotBlocks, focusedId);
    }

    /// <summary>Working sets logged and planned across the session, for the header (session.js keeps them current).</summary>
    public (int Done, int Planned) SetProgress() =>
        (Session.Exercises.Sum(e => e.Sets.Count(s => !s.IsWarmup)), Session.Exercises.Sum(e => Math.Max(e.WorkingSets, e.Sets.Count(s => !s.IsWarmup))));

    /// <param name="index">The card's place in the session, which decides Move up, Move down and Superset with next.</param>
    public ExerciseCardViewModel CardFor(
        SessionExercise exercise,
        int index,
        int? openId = null,
        bool inSuperset = false,
        bool canLinkNext = false,
        string? supersetLetter = null,
        bool? folded = null)
    {
        var settings = Settings.GetValueOrDefault(exercise.ExerciseId);
        var suggestion = Suggestions.GetValueOrDefault(exercise.Id);
        var bar = PlateMath.BarFor(exercise.Exercise.Equipment, settings?.BarWeightKg, ProfileBarKg);
        return new ExerciseCardViewModel(
            exercise,
            suggestion,
            settings?.Note,
            bar,
            IsFirst: index == 0,
            IsLast: index == Session.Exercises.Count - 1,
            LastTime: LastTime.GetValueOrDefault(exercise.Id),
            IsActive: Session.IsActive,
            Folded: folded ?? (Session.IsActive && exercise.Id != openId),
            InSuperset: inSuperset,
            CanLinkNext: canLinkNext,
            SupersetLetter: supersetLetter,
            ShowRpe: ShowRpe,
            Ramp: Session.IsActive && RampPlatesKg is { } plates ? WarmupRamp.For(exercise, suggestion, bar, plates) : []);
    }

    public SupersetCardViewModel SupersetCardFor(SupersetBlock<SessionExercise> block, int startIndex, bool folded)
    {
        var cards = new List<ExerciseCardViewModel>(block.Items.Count);
        for (var k = 0; k < block.Items.Count; k++)
        {
            var index = startIndex + k;
            var isLastInBlock = k == block.Items.Count - 1;
            var canLinkNext = isLastInBlock && index < Session.Exercises.Count - 1;
            cards.Add(CardFor(
                block.Items[k],
                index,
                inSuperset: true,
                canLinkNext: canLinkNext,
                supersetLetter: SupersetRules.MemberLabel(k),
                folded: false));
        }

        return new SupersetCardViewModel(block.Group!.Value, cards, Session.IsActive, folded);
    }
}

public record SupersetCardViewModel(int Group, IReadOnlyList<ExerciseCardViewModel> Cards, bool IsActive, bool Folded);

public record ExerciseCardViewModel(
    SessionExercise Exercise,
    ProgressionSuggestion? Suggestion,
    string? Note = null,
    decimal? BarKg = null,
    bool IsFirst = true,
    bool IsLast = true,
    IReadOnlyList<LoggedSet>? LastTime = null,
    bool IsActive = true,
    bool Folded = false,
    bool InSuperset = false,
    bool CanLinkNext = false,
    string? SupersetLetter = null,
    bool ShowRpe = false,
    IReadOnlyList<SetTarget>? Ramp = null)
{
    /// <summary>The n-th working set (0-based) of the last session, as the Last column shows it.</summary>
    public string? LastFor(int index) =>
        LastTime is { } last && index < last.Count ? Plate.Web.Features.Format.Set(last[index]) : null;

    /// <summary>Targets come from the last set logged in this session rather than a progression suggestion.</summary>
    public bool Carried => Suggestion is not { Sets.Count: > 0 };

    /// <summary>
    /// The target for the n-th working set (0-based), repeating the last one past the planned count. Without a
    /// suggestion (no history yet), the last working set logged in this session, so the next rows start from it.
    /// </summary>
    public SetTarget? TargetFor(int index)
    {
        if (Suggestion is { Sets.Count: > 0 } s)
        {
            return s.Sets[Math.Min(index, s.Sets.Count - 1)];
        }

        var last = Exercise.Sets.Where(x => !x.IsWarmup).MaxBy(x => x.SetNumber);
        return last is null ? null : new SetTarget(last.WeightKg, last.Amount);
    }
}

/// <summary>The exercise sheet inside a workout: what was done before (SPEC 7).</summary>
public record ExerciseHistoryViewModel(Exercise Exercise, ExerciseHistory History, DateOnly Today, bool ShowRpe, decimal IncrementKg, bool OtherWay)
{
    /// <summary>Only where the estimate is of the weight entered: with bodyweight or a counterweight in it, or for a hold, it isn't.</summary>
    public IReadOnlyList<LoadRow> Loads =>
        History.RecentBest is { } best && Exercise is { IsTimed: false, IsAssisted: false, BodyweightShare: null } && Exercise.Equipment != Equipment.Bodyweight
            ? LoadTable.For(best.Value, IncrementKg) : [];
}

/// <param name="FirstTimes">Exercises done for the first time: a baseline, listed apart from the records.</param>
public record SummaryViewModel(SessionSummary Summary, IReadOnlyList<PersonalRecord> Records, IReadOnlyList<PersonalRecord> FirstTimes);

public record ProgressViewModel(
    IReadOnlyList<ExerciseOption> Exercises,
    ExerciseOption? Selected,
    IReadOnlyList<E1rmPoint> E1rm,
    VolumeComparison Volume,
    Plate.Web.Features.Body.WeightChart Weight,
    IReadOnlyList<Plate.Web.Features.Body.CalorieDay> Calories,
    Plate.Web.Features.Food.WeekCard? Week,
    IReadOnlyList<Plate.Core.Analysis.Recommendation> Recommendations);

/// <param name="Ramp">The warm-up sets that lead up to the weight, each with its plates.</param>
public record PlatesViewModel(int SessionExerciseId, decimal BarKg, decimal? TargetKg, PlateLoad? Load, IReadOnlyList<(SetTarget Set, PlateLoad Load)> Ramp);

/// <param name="DefaultWorkingSets">The profile's default set count, used where an exercise leaves its own empty.</param>
/// <param name="DefaultRestSeconds">The profile's rest time, used where an exercise leaves its own empty.</param>
public record TemplateEditViewModel(WorkoutTemplate Template, IReadOnlyDictionary<int, UserExerciseSettings> Settings, int DefaultWorkingSets, int DefaultRestSeconds);

/// <param name="ProfileIncrementKg">The profile's weight increase, used while the exercise leaves its own empty.</param>
public record ExerciseSettingsFormViewModel(Exercise Exercise, UserExerciseSettings? Settings, decimal ProfileBarKg, decimal ProfileIncrementKg, string ReturnUrl);

/// <param name="Multi">Several can be picked at once (adding); Swap picks one.</param>
/// <param name="AlreadyIn">Exercises already in the template or session, marked "Added".</param>
/// <param name="CurrentId">The exercise being swapped out: listed and marked, but not a choice.</param>
/// <param name="AddTo">"template:{id}" or "session:{id}": where a custom exercise created from here goes.</param>
public record ExercisePickerViewModel(
    Plate.Core.Text.LocalText Title,
    string PostUrl,
    string BackUrl,
    IReadOnlyList<Exercise> Exercises,
    bool Multi = false,
    IReadOnlySet<int>? AlreadyIn = null,
    int? CurrentId = null,
    string? AddTo = null);

/// <summary>Reorder mode for a template's or a session's exercises.</summary>
public record ReorderViewModel(string PostUrl, string BackUrl, IReadOnlyList<(int Id, string Name)> Items);

/// <param name="ReturnUrl">Where the page was opened from; null from the list of exercises.</param>
public record ExerciseViewModel(Exercise Exercise, string? ReturnUrl);

/// <summary>A custom exercise's form: new (Id null) or existing. AddTo is where a new one goes after it is made.</summary>
/// <param name="Used">A workout or template has it, so it can be archived but not deleted.</param>
public record CustomExerciseViewModel(int? Id, string Name, Muscle PrimaryMuscle, Equipment Equipment, IReadOnlyList<Muscle> SecondaryMuscles, (string Kind, int Id)? AddTo, bool Used = false, bool IsTimed = false, bool Bodyweight = false, bool Assisted = false, bool Unilateral = false);

/// <summary>One exercise's fields in the template editor.</summary>
public record TemplateExerciseFormViewModel(TemplateExercise Item, int DefaultWorkingSets, int DefaultRestSeconds);

public record AdminUnlockViewModel(string ReturnUrl, bool HasPasskey);

/// <summary>Settings' protein note with today's numbers; sent out of band after the profile saves itself.</summary>
public record ProteinNoteViewModel(UserProfile Profile, Plate.Web.Features.Food.DailyTargets? Targets, bool OutOfBand = false);

public record TemplateNameFormViewModel(int TemplateId, string Name);

/// <param name="From">The chosen day, or null for the latest meals of the same kind.</param>
public record CopyMealViewModel(DateOnly Date, Meal Meal, DateOnly Today, DateOnly? From, IReadOnlyList<Plate.Web.Features.Food.MealToCopy> Meals);

public record QuickAddViewModel(DateOnly Date, Meal Meal);

public record SaveMealFormViewModel(DateOnly Date, Meal Meal, string DefaultName);

public record SavedMealViewModel(SavedMeal Meal, DateOnly Date, Meal LogTo);

/// <param name="Targets">The targets in force on the day shown; null on a past day before the first estimate.</param>
/// <param name="TargetsStart">When that is so, the day targets start (the first estimate).</param>
/// <param name="PreviousDay">The day before, whose meals can be copied (their names and kcal show in the add sheet).</param>
public record FoodDayViewModel(
    Plate.Web.Features.Food.DayLog Day,
    DateOnly Today,
    Plate.Web.Features.Food.DailyTargets? Targets,
    Plate.Web.Features.Food.WeekCard? Week,
    DateOnly? TargetsStart = null,
    Plate.Web.Features.Food.DayLog? PreviousDay = null,
    bool PhotoAvailable = false, bool ShowNotes = false, FoodDay? Notes = null,
    IReadOnlyList<RecentRowModel>? Fits = null);

/// <summary>One food to log again (the Recent tab, typed suggestions).</summary>
public record RecentRowModel(Plate.Web.Features.Food.RecentFood Food, DateOnly Date, Meal Meal);

/// <summary>The Type tab's matches from the account's own log for what is being typed (SPEC 5.10).</summary>
public record TypeSuggestionsModel(IReadOnlyList<Plate.Web.Features.Food.RecentFood> Foods, DateOnly Date, Meal Meal);

public record FoodAddViewModel(
    DateOnly Date,
    Meal Meal,
    string Tab,
    string? Text,
    Plate.Core.Text.LocalText? Error,
    string? Query,
    IReadOnlyList<Plate.Web.Features.Food.FoodMatch> Local,
    Plate.Core.Nutrition.ProductSearch? OpenFoodFacts,
    IReadOnlyList<Plate.Web.Features.Food.RecentFood> Recents,
    IReadOnlyList<SavedMeal> SavedMeals,
    bool LabelAvailable = false,
    IReadOnlyDictionary<int, decimal>? LastGrams = null,
    ManualFoodFormModel? Manual = null,
    IReadOnlyList<Plate.Web.Features.Food.RecipeSummary>? Recipes = null,
    bool VoiceAvailable = false,
    FoodCategory? Category = null,
    bool PhotoAvailable = false,
    bool MostProtein = false)
{
    /// <summary>The address's sort for <see cref="MostProtein"/>; anything else is the best match first.</summary>
    public const string ProteinSort = "protein";
}

/// <summary>The recipe editor (SPEC 7 Food): a new recipe when the draft has no id.</summary>
/// <param name="Rows">The draft's ingredients as cards.</param>
public record RecipeEditorModel(DateOnly Date, Meal Meal, Plate.Web.Features.Food.RecipeDraft Draft, IReadOnlyList<ReviewCardModel> Rows,
    Plate.Core.Text.LocalText? Error = null);

/// <summary>One food on Check foods or in the recipe editor (_ReviewCard): the row with what the card needs to show its amount and source.</summary>
/// <param name="Key">The row's index in the posted list: its position on Check foods, a random key for a row added in the recipe editor.</param>
/// <param name="Unit">Grams or ml (SPEC 4): a database food's own unit, or ml for an estimate read as a drink. Always grams in a recipe (5.12).</param>
/// <param name="Source">Where the values come from: ai, usda, mine (the account's own food), off (Open Food Facts) or db.</param>
/// <param name="UnitGrams">The weight of one piece, pack or serving (<paramref name="Of"/>), when known; the count is derived from it.</param>
/// <param name="InUnits">The amount starts counted (the text gave a count) rather than in grams.</param>
/// <param name="Estimating">The detailed AI estimate is loading in the background for this unmatched row.</param>
/// <param name="Ingredient">A recipe's ingredient: it writes items.Index, so rows added in any order still bind, and a database
/// food's values can't be edited, since saving takes the food's own.</param>
/// <param name="Included">Ticked; a refused save gives unticked rows back unticked.</param>
public record ReviewCardModel(Plate.Web.Features.Food.ConfirmItem Item, string Key, int Position, FoodUnit Unit, string Source,
    decimal? UnitGrams, Plate.Core.Nutrition.CountUnit Of, bool InUnits, bool Estimating = false, bool Ingredient = false, bool Included = true)
{
    public static ReviewCardModel For(ConfirmViewModel model, int index)
    {
        var item = model.Items[index];
        var estimating = model.PendingEstimate && item.FoodItemId is null && item.Confidence == Plate.Web.Features.Food.Confidence.Low;
        return Create(item, model.FoodOf(item), index.ToString(System.Globalization.CultureInfo.InvariantCulture), index, model.UnitOf(item)) with { Estimating = estimating };
    }

    /// <summary>An ingredient in the recipe editor. 1 ml counts as 1 g there, so its amount always shows g.</summary>
    public static ReviewCardModel ForIngredient(Plate.Web.Features.Food.ConfirmItem item, Plate.Web.Features.Food.ReviewFood? food, string key, int position, bool included = true) =>
        Create(item, food, key, position, FoodUnit.Grams) with { Ingredient = true, Included = included };

    private static ReviewCardModel Create(Plate.Web.Features.Food.ConfirmItem item, Plate.Web.Features.Food.ReviewFood? food, string key, int position, FoodUnit unit)
    {
        var of = item.Count?.Of ?? Plate.Core.Nutrition.CountUnit.Piece;
        var weights = food?.Weights;
        var weight = of switch
        {
            Plate.Core.Nutrition.CountUnit.Pack => weights?.Pack,
            Plate.Core.Nutrition.CountUnit.Serving => weights?.Serving,
            _ => weights?.Piece,
        };
        // An estimate's piece is what the parser counted it as; a database food's is its own weight for that unit.
        var unitGrams = weight is > 0 ? weight
            : item.Count is { Units: > 0 } count && item.Grams > 0 ? Math.Round(item.Grams / count.Units, 1, MidpointRounding.AwayFromZero)
            : null;
        return new ReviewCardModel(item, key, position, unit, item.FoodItemId is null ? "ai" : SourceKey(food?.Source, food?.Own == true),
            unitGrams, of, item.Count is not null && unitGrams is not null);
    }

    /// <summary>The card's source for a database food; the Change food sheet gives its candidates the same keys.</summary>
    public static string SourceKey(FoodSource? source, bool own) =>
        own ? "mine" : source switch { FoodSource.Usda => "usda", FoodSource.OpenFoodFacts => "off", _ => "db" };

    /// <summary>The same for a search result, whose source is the column's text ("Usda").</summary>
    public static string SourceKey(string? source, bool own) =>
        SourceKey(Enum.TryParse<FoodSource>(source, out var parsed) ? parsed : null, own);
}

/// <param name="Foods">The rows' database foods: their unit (SPEC 4), source and weights. Read when the page is shown.</param>
/// <param name="PendingEstimate">At least one unmatched row is still waiting for the background estimator.</param>
public record ConfirmViewModel(DateOnly Date, Meal Meal, string Text, string? AiModel, IReadOnlyList<Plate.Web.Features.Food.ConfirmItem> Items, Plate.Core.Text.LocalText? Warning, int? ParseRunId = null, Guid RequestId = default,
    IReadOnlyDictionary<int, Plate.Web.Features.Food.ReviewFood>? Foods = null, bool PendingEstimate = false, bool FromPhoto = false)
{
    /// <summary>Ml for a food from a per-100 ml label, and for anything the parser read as a drink (1 ml taken as 1 g).</summary>
    public FoodUnit UnitOf(Plate.Web.Features.Food.ConfirmItem item) =>
        item.Liquid || FoodOf(item)?.Unit == FoodUnit.Millilitres ? FoodUnit.Millilitres : FoodUnit.Grams;

    public Plate.Web.Features.Food.ReviewFood? FoodOf(Plate.Web.Features.Food.ConfirmItem item) =>
        item.FoodItemId is { } id && Foods?.TryGetValue(id, out var food) == true ? food : null;
}

/// <param name="AddedByAnother">The food is a shared manual one another account added (SPEC 7).</param>
/// <param name="LastGrams">This account's last amount for the product (SPEC 5.10), or null.</param>
public record BarcodeViewModel(DateOnly Date, Meal Meal, string Code, Plate.Web.Features.Food.BarcodeResult Result, bool AddedByAnother = false, bool LabelAvailable = false, decimal? LastGrams = null,
    string? SearchQuery = null, FoodCategory? SearchCategory = null, string? SearchSort = null, ManualFoodFormModel? Manual = null, Plate.Core.Text.LocalText? Error = null);

/// <summary>The manual food form (SPEC 7), on the Label tab, after a barcode miss, and filled from a label photo (6.6).</summary>
/// <param name="Barcode">A scanned code, sent as a hidden field after a barcode miss.</param>
/// <param name="BarcodeField">Whether the optional barcode field is shown (everywhere except after a barcode miss).</param>
/// <param name="BarcodeValue">Pre-fills the optional barcode field, e.g. with a code found in the label photo.</param>
/// <param name="Share">The share choice, kept when a label photo redraws the form.</param>
/// <param name="TypedGrams">"You ate" as typed before a label photo; it wins over the label's serving.</param>
/// <param name="TypedServing">"One serving" as typed before a label photo; used when the label prints none.</param>
/// <param name="DeclinedBarcode">A code whose shared food the user turned down; while the field holds it the food stays private.</param>
public record ManualFoodFormModel(
    DateOnly Date,
    Meal Meal,
    string? Barcode,
    string? Name,
    bool BarcodeField,
    Plate.Core.Nutrition.LabelValues? Label = null,
    int? LabelScanId = null,
    bool LabelAvailable = false,
    string? BarcodeValue = null,
    bool Share = true,
    decimal? TypedGrams = null,
    decimal? TypedServing = null,
    string? InvalidField = null,
    bool Submitted = false,
    FoodUnit? Unit = null,
    string? DeclinedBarcode = null,
    string? AttemptedGrams = null,
    string? AttemptedServing = null,
    FoodCategory? Category = null);

/// <summary>A food the app already has for a barcode in the manual form, offered instead of a new one (SPEC 7).</summary>
/// <param name="Own">The user's own private food; rejecting it clears the barcode, since one account can't have two foods with it.</param>
/// <param name="SharedByYou">A shared food this user added; rejecting it keeps the new one private, as for another account's.</param>
public record KnownBarcodeModel(DateOnly Date, Meal Meal, string Code, FoodItem Item, bool Own, bool AddedByAnother, bool SharedByYou);

/// <param name="ModelInfo">The current model's catalog entry, or null when the catalog can't be loaded or no longer lists it.</param>
/// <param name="Effort">The reasoning effort picked for the task, or null for the model's lowest.</param>
public record AiTaskStatus(Plate.Web.Integrations.AiTask Task, string Model, Plate.Web.Integrations.OpenRouterModel? ModelInfo, string? Effort = null);

public record OpenRouterStatus(Plate.Web.Integrations.OpenRouterKeyStatus Key, IReadOnlyList<AiTaskStatus> Tasks);

/// <param name="Models">Null when OpenRouter's model list can't be loaded.</param>
/// <param name="Effort">The reasoning effort picked for the task, or null for the model's lowest.</param>
/// <param name="CurrentInfo">The current model's catalog entry, with the efforts it takes; null when unknown.</param>
/// <param name="Changes">How it did before and after its model or effort was changed, newest first; null or empty when it wasn't.</param>
/// <param name="Corrected">For the parser: what was corrected in the parses saved in the last 30 days, food by food.</param>
public record ModelPickerViewModel(Plate.Web.Integrations.AiTask Task, IReadOnlyList<Plate.Web.Integrations.OpenRouterModel>? Models, string Current,
    IReadOnlyDictionary<string, Plate.Core.Nutrition.ModelStats>? Accuracy = null, string? Effort = null, Plate.Web.Integrations.OpenRouterModel? CurrentInfo = null,
    Plate.Core.Nutrition.ParseCorrectionBreakdown? Corrected = null, IReadOnlyList<Plate.Core.Admin.ModelChange>? Changes = null);

public record FeedbackFormViewModel(Plate.Web.Features.Feedback.ReportDraft Draft, Guid ClientId, string? TraceId, string? Page);

/// <summary>The five places of the admin area, in the order of their tabs.</summary>
public enum AdminPlace
{
    Inbox,
    Food,
    People,
    AI,
    System,
}

/// <summary>A page's list (_AdminLayout): alone on a phone, and beside what was opened from it on a wide screen.</summary>
/// <param name="View">The partial view that draws it.</param>
/// <param name="Open">The row that is open, by its id or its last address part; null on the list's own page.</param>
public record AdminList(string View, object Model, string? Open = null)
{
    /// <summary>TempData: the report just marked Fixed, for the way to What's new, and a reply that Undo brought back.</summary>
    public const string FixedKey = "AdminFixed", TypedReplyKey = "AdminTypedReply";
}

/// <summary>The place of an opened one in its list, and the way to the next.</summary>
/// <param name="Count">How many the list has, "100+" when it stops there.</param>
/// <param name="Url">The next one; null on the last.</param>
public record AdminNext(int Place, string Count, string? Url)
{
    /// <summary>Null when it isn't in the list, or is alone there.</summary>
    /// <param name="most">Where the list stops.</param>
    public static AdminNext? Of(IReadOnlyList<string> ids, string open, Func<string, string> url, int most = int.MaxValue)
    {
        var place = ids.ToList().IndexOf(open) + 1;
        return place == 0 || ids.Count < 2 ? null : new(place, ids.Count < most ? $"{ids.Count}" : $"{ids.Count}+", place < ids.Count ? url(ids[place]) : null);
    }
}

/// <param name="Week">The last seven days.</param>
/// <param name="OpenErrors">The errors that aren't dealt with, whenever they happened.</param>
/// <param name="NewErrors">Those of them that are new in the running version, or came back and happened in it.</param>
/// <param name="Requests">To outside services in the last <see cref="Plate.Web.Features.Admin.UsageAdmin.TotalDays"/> days, <paramref name="Failures"/> among them.</param>
public record AdminSystem(Plate.Core.Admin.UseWeek Week, int OpenErrors, int NewErrors, long Requests, long Failures, bool Counting);

/// <summary>The AI place's list.</summary>
/// <param name="Rates">How each task's model did, for the tasks where that is known and there is enough to judge by.</param>
public record AdminAi(OpenRouterStatus Status, Plate.Web.Features.Admin.MonthSpending Month, IReadOnlyDictionary<Plate.Web.Integrations.AiTask, Plate.Core.Nutrition.ModelStats> Rates);

/// <param name="Names">The models' names in OpenRouter's lists by their id; one that isn't listed any more has none.</param>
public record AdminSpending(Plate.Web.Features.Admin.MonthSpending Month, IReadOnlyDictionary<string, string> Names);

/// <param name="Invites">The open ones.</param>
public record AdminPeople(List<Plate.Web.Features.Admin.PersonRow> People, List<Plate.Web.Features.Admin.InviteRow> Invites);

public record AdminPerson(Plate.Web.Features.Admin.PersonDetail Person, NewPasswordReset? Created);

/// <summary>A password reset link just made: the only time its link can be shown.</summary>
public record NewPasswordReset(string Link, DateTimeOffset ExpiresAt);

/// <summary>An invite just made: the only time its link can be shown.</summary>
public record NewInvite(string? Note, string Link, DateTimeOffset ExpiresAt);

/// <param name="Earlier">Invites that were used, revoked or ran out.</param>
public record AdminInvitesPage(int Open, List<Plate.Web.Features.Admin.InviteRow> Earlier, NewInvite? Created);

/// <param name="Who">"you", the account's email, or "over SSH".</param>
public record AdminAuditRow(Plate.Web.Data.AdminAudit Entry, string Who);

/// <param name="All">With the entries that changed nothing: unlocks, locks, key tests, opened label photos and reports that were only opened.</param>
public record AdminAuditPage(bool All, IReadOnlyList<AdminAuditDay> Days);

/// <summary>The audit log's entries of one day in the account's own zone.</summary>
public record AdminAuditDay(DateOnly Day, IReadOnlyList<AdminAuditRow> Rows);

/// <summary>What the Inbox shows, as it stands in the address; nothing chosen is what waits for an answer.</summary>
public class AdminInboxFilter
{
    public const string LastYear = "365d";

    /// <summary>"all" or one status; null for what waits.</summary>
    public string? Status { get; set; }

    public string? Since { get; set; }
    public Plate.Web.Features.Feedback.InboxKind? Kind { get; set; }
    public Plate.Core.Domain.FeedbackArea? Area { get; set; }
    public string? Person { get; set; }

    /// <summary>The words searched for.</summary>
    public string? Q { get; set; }

    /// <summary>What is chosen, for the links to a report and back, so that the list stays as it was; empty when nothing is.</summary>
    public string Query => Without(null);

    /// <summary>The same without one choice, for the button that removes it.</summary>
    public string Without(string? name) => AdminQuery.Of([.. new (string Name, string? Value)[]
    {
        ("status", Status is Plate.Web.Features.Feedback.InboxFilter.Waiting ? null : Status), ("since", Since is LastYear ? null : Since),
        ("kind", Kind?.ToString()), ("area", Area?.ToString()), ("person", Person), ("q", Q?.Trim()),
    }.Where(v => v.Name != name && !string.IsNullOrEmpty(v.Value))]);
}

public static class AdminQuery
{
    /// <summary>"?a=1&amp;b=2" of the values that aren't null, or nothing.</summary>
    public static string Of(params (string Name, string? Value)[] values) =>
        QueryString.Create(values.Where(v => v.Value is not null).Select(v => KeyValuePair.Create(v.Name, v.Value))).ToString();
}

/// <param name="Day">What each account did in the last 24 hours, only for an Inbox with nothing in it.</param>
public record AdminInbox(AdminInboxFilter Filter, Plate.Web.Features.Feedback.InboxContent Content, IReadOnlyList<(string Id, string Name)> People,
    IReadOnlyList<Plate.Web.Features.Feedback.AccountActivity>? Day)
{
    /// <summary>Every error, those dealt with too.</summary>
    public const string ErrorsUrl = "/admin?status=all&kind=Errors";
}

/// <param name="Flagged">Only those corrected or rated down, as when nothing is chosen.</param>
public record AdminParseList(bool Flagged, string Since, IReadOnlyList<Plate.Web.Features.Feedback.ParseRow> Runs)
{
    public const string DefaultSince = "30d";

    /// <summary>How many the list has at most.</summary>
    public const int Most = 100;

    public string Query => AdminQuery.Of(("since", Since == DefaultSince ? null : Since), ("flagged", Flagged ? null : "false"));

    public AdminNext? NextTo(int id) => AdminNext.Of([.. Runs.Select(r => $"{r.Id}")], $"{id}", next => $"/admin/parses/{next}{Query}", Most);
}

/// <param name="People">The names of the accounts in it.</param>
/// <param name="FoodPages">Which of the two foods can be corrected under Food.</param>
public record AdminSwap(Plate.Core.Nutrition.SwappedFoods Pair, IReadOnlyDictionary<string, string> People, IReadOnlyDictionary<int, string> FoodPages)
{
    /// <summary>The last part of its address.</summary>
    public static string Key(Plate.Core.Nutrition.SwappedFoods pair) => $"{pair.Suggested.Id ?? 0}/{pair.Saved.Id ?? 0}";

    public static string Before(Plate.Core.Nutrition.SwappedFoods pair) => pair.Suggested.Id is null ? "No match" : pair.Suggested.Name ?? "?";

    public static string After(Plate.Core.Nutrition.SwappedFoods pair) => pair.Saved.Id is null ? "Values of their own" : pair.Saved.Name ?? "?";
}

/// <summary>A saved meal read again with today's models, on its page.</summary>
/// <param name="Job">The try of this meal, running or done; null before one.</param>
/// <param name="Busy">Whether a try of something else is running.</param>
/// <param name="Then">What was suggested when it was typed.</param>
/// <param name="Query">The page's own address after "?", which a try comes back to.</param>
public record AdminAgain(int RunId, Plate.Web.Features.Admin.EvalJob? Job, bool Busy, IReadOnlyList<Plate.Web.Features.Feedback.EvalFresh> Then, string Query);

/// <param name="Week">How often it happened in the last seven days.</param>
public record AdminErrorPage(Plate.Core.Domain.ErrorEvent Error, int Week, IReadOnlyList<Plate.Web.Features.Feedback.FeedbackRow> Reports);

/// <param name="Show">Problems when nothing is chosen, as for parses.</param>
public record AdminLabelList(string Since, Plate.Web.Features.Feedback.LabelScanFilter Show, IReadOnlyList<Plate.Web.Features.Feedback.LabelScanRow> Scans)
{
    public const string DefaultSince = "30d";

    /// <summary>How many the list has at most.</summary>
    public const int Most = 100;

    public AdminNext? NextTo(int id) => AdminNext.Of([.. Scans.Select(s => $"{s.Id}")], $"{id}", next => $"/admin/labels/{next}{Query}", Most);

    public string Query => AdminQuery.Of(("since", Since == DefaultSince ? null : Since), ("show", Show == Plate.Web.Features.Feedback.LabelScanFilter.Problems ? null : Show.ToString()));
}

/// <param name="ShowPhotos">Whether a passkey was used lately, which the photos need; otherwise the page has a button that asks.</param>
/// <param name="FoodId">The food it was saved as, when it can be corrected under Food.</param>
public record AdminLabelScan(Plate.Web.Features.Feedback.LabelScanDetail Detail, bool ShowPhotos, int? FoodId);

/// <param name="Search">What was searched for; null shows the latest foods typed in by hand.</param>
public record AdminFoodList(string? Search, IReadOnlyList<Plate.Web.Features.Admin.SharedFoodRow> Foods)
{
    public string Query => QueryOf(Search);

    public static string QueryOf(string? search) => AdminQuery.Of(("q", string.IsNullOrWhiteSpace(search) ? null : search));
}

/// <param name="ParserModels">The models a run can try, as in the task's own picker; empty when OpenRouter's list can't be loaded.</param>
public record AdminEvalPage(Plate.Web.Features.Admin.EvalJob? Job, string ParserModel, string MatcherModel, bool HasKey,
    IReadOnlyList<Plate.Web.Integrations.OpenRouterModel> ParserModels, IReadOnlyList<Plate.Web.Integrations.OpenRouterModel> MatcherModels);

/// <summary>The links to the other pages of a list; nothing is shown when there is only one.</summary>
/// <param name="Url">The address of a page.</param>
public record PagerViewModel(int Number, int Pages, Func<int, string> Url);
