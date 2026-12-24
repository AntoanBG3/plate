using Plate.Core.Domain;
using Plate.Core.Training;
using Plate.Web.Features.Analytics;
using Plate.Web.Features.Training;

namespace Plate.Web.ViewModels;

public record LoginViewModel(string? Email, string? ReturnUrl, string? Error);

public enum JoinState
{
    Form,
    Invalid,
    SignedIn,
}

public record JoinViewModel(string Token, JoinState State, Language Language, string? Name = null, string? Email = null, IReadOnlyList<string>? Errors = null,
    bool Trainer = false);

public enum ResetState
{
    Form,
    Invalid,
    SignedIn,
}

public record ResetViewModel(string Token, ResetState State, Language Language, string? Email = null, IReadOnlyList<string>? Errors = null);

public record TodayViewModel(
    string DisplayName,
    DateOnly Today,
    BodyweightEntry? TodayWeight,
    BodyweightEntry? LatestWeight,
    WorkoutSession? ActiveSession,
    WorkoutTemplate? NextTemplate,
    bool HasTemplates,
    Plate.Core.Nutrition.Totals Eaten,
    Plate.Web.Features.Food.DailyTargets Targets,
    IReadOnlyList<Plate.Core.Nutrition.TrendPoint> RecentWeights,
    string? LastFood,
    Plate.Core.Nutrition.DayQuality Quality,
    IReadOnlyList<Plate.Core.Nutrition.CutCheckIn> CutChecks,
    DateOnly? DietBreakUntil,
    Plate.Web.Features.Summary.WeeklySummaryState Weekly,
    IReadOnlyList<Plate.Web.Features.Training.HistoryItem>? DoneToday = null,
    IReadOnlyList<Plate.Web.Features.Programs.AssignedProgramListItem>? NewPrograms = null,
    Plate.Core.Analysis.Recommendation? Advice = null);

public record TrainViewModel(WorkoutSession? ActiveSession, IReadOnlyList<WorkoutTemplate> Templates, IReadOnlyList<Plate.Web.Features.Programs.AssignedProgramListItem> Programs);

/// <param name="Request">The account's last request for the role; null when it never asked.</param>
public record TrainerRequestViewModel(bool IsTrainer, TrainerRequest? Request);

public record ProgramEditViewModel(TrainingProgram Program, IReadOnlyList<Plate.Web.Features.Programs.AssignedPerson> People,
    IReadOnlyList<Plate.Web.Features.Programs.WrittenComment> Comments);

/// <summary>The form for one of the account's own foods: a new one when <paramref name="Id"/> is null.</summary>
public record OwnFoodViewModel(int? Id, Plate.Web.Features.Food.OwnFoodInput Food);

/// <summary>The form for a measurement: a new one when <paramref name="Id"/> is null.</summary>
/// <param name="Todays">For a new one, the measurement today already has, or null.</param>
public record MeasurementViewModel(int? Id, DateOnly Date, decimal? WeightKg, decimal? WaistCm, DateOnly Today, BodyweightEntry? Todays = null);

/// <param name="Library">The library's exercises by the name the plans use, which can be called something else now (SPEC 14.14).</param>
public record StarterPlansViewModel(IReadOnlyList<StarterPlan> Plans, string RecommendedId, IReadOnlyDictionary<string, Exercise> Library);

/// <summary>One row in an exercise card: a logged set, or an empty row to fill in, pre-filled from the suggestion when there is one.</summary>
/// <param name="Number">The working set's position in its card; rows sent alone get theirs from session.js.</param>
/// <param name="Carried">The target is the last set logged, not a suggestion, so a newer logged set replaces it.</param>
/// <param name="Last">The same set last time ("77.5 × 10"), for the Last column; session.js fills rows sent alone.</param>
/// <param name="Category">Cardio and stretching have one field for the time instead of weight and reps (SPEC 14.12).</param>
/// <param name="TargetSeconds">The time suggested in that field.</param>
public record SetRowViewModel(int SessionExerciseId, bool IsWarmup, SetEntry? Logged, Guid ClientId, SetTarget? Target = null, int? Number = null, bool Carried = false, string? Last = null,
    ExerciseCategory Category = ExerciseCategory.Strength, int? TargetSeconds = null)
{
    public static SetRowViewModel Blank(int sessionExerciseId, bool isWarmup, SetTarget? target = null, ExerciseCategory category = ExerciseCategory.Strength, int? targetSeconds = null) =>
        new(sessionExerciseId, isWarmup, null, Guid.NewGuid(), target, Category: category, TargetSeconds: targetSeconds);

    /// <param name="set">With its exercise loaded.</param>
    public static SetRowViewModel For(SetEntry set) => new(set.SessionExerciseId, set.IsWarmup, set, set.ClientId, Category: set.SessionExercise.Exercise.Category);

    /// <summary>
    /// The row for a set the phone sent. Blank when that set was deleted meanwhile, or its exercise removed, so a retry
    /// from the offline queue doesn't put it back on screen.
    /// </summary>
    public static SetRowViewModel AfterLog(SetEntry set) =>
        set.DeletedAt is null && set.SessionExercise.DeletedAt is null ? For(set) : Blank(set.SessionExerciseId, set.IsWarmup, category: set.SessionExercise.Exercise.Category);
}

/// <param name="LastTime">The previous session's working sets per session exercise, for the "Last time" line.</param>
public record SessionViewModel(
    WorkoutSession Session,
    IReadOnlyDictionary<int, ProgressionSuggestion?> Suggestions,
    IReadOnlyDictionary<int, UserExerciseSettings> Settings,
    decimal ProfileBarKg,
    IReadOnlyDictionary<int, IReadOnlyList<LoggedSet>> LastTime,
    string? LastWorkoutNote = null)
{
    /// <summary>Contiguous superset blocks and standalone exercises in session order (SPEC section 7).</summary>
    public IReadOnlyList<SupersetBlock<SessionExercise>> Blocks() =>
        SupersetRules.Group(Session.Exercises.OrderBy(e => e.SortOrder).ToList(), e => e.SupersetGroup);

    /// <summary>
    /// The card shown open in an active session (SPEC 7): the one a move, swap or add just focused, else the first with a
    /// planned set or warm-up not logged yet. Null when every planned set is logged: all cards fold.
    /// </summary>
    public int? OpenExerciseId(string? focus) =>
        focus is { } f && f.StartsWith("ex-", StringComparison.Ordinal) && int.TryParse(f[3..], out var id) && Session.Exercises.Any(e => e.Id == id)
            ? id
            : Session.Exercises.FirstOrDefault(e => e.Sets.Count(s => !s.IsWarmup) < e.WorkingSets || e.Sets.Count(s => s.IsWarmup) < e.WarmupSlots)?.Id;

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
        return new ExerciseCardViewModel(
            exercise,
            Suggestions.GetValueOrDefault(exercise.Id),
            settings?.Note,
            PlateMath.BarFor(exercise.Exercise.Equipment, settings?.BarWeightKg, ProfileBarKg),
            IsFirst: index == 0,
            IsLast: index == Session.Exercises.Count - 1,
            LastTime: LastTime.GetValueOrDefault(exercise.Id),
            IsActive: Session.IsActive,
            Folded: folded ?? (Session.IsActive && exercise.Id != openId),
            InSuperset: inSuperset,
            CanLinkNext: canLinkNext,
            SupersetLetter: supersetLetter);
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
    string? SupersetLetter = null)
{
    /// <summary>The n-th working set (0-based) of the last session, as the Last column shows it.</summary>
    public string? LastFor(int index) =>
        LastTime is { } last && index < last.Count ? $"{last[index].WeightKg.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture)} × {last[index].Reps}" : null;

    public ExerciseCategory Category => Exercise.Exercise.Category;

    /// <summary>Targets come from the last set logged in this session rather than a progression suggestion.</summary>
    public bool Carried => Suggestion is not { Sets.Count: > 0 };

    /// <summary>The time suggested for the next sets of a timed exercise: the last one logged here, else the planned one. Null for strength.</summary>
    public int? TargetSeconds => !Category.IsTimed() ? null
        : Exercise.Sets.Where(x => !x.IsWarmup).MaxBy(x => x.SetNumber)?.DurationSeconds
            ?? Plate.Web.Features.Localization.SetText.PlannedSeconds(Exercise.DurationSeconds, Category);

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
        return last is null || Category.IsTimed() ? null : new SetTarget(last.WeightKg, last.Reps);
    }
}

/// <param name="FirstTimes">Exercises done for the first time: a baseline, listed apart from the records.</param>
/// <param name="Burned">Null when no weight was ever measured.</param>
public record SummaryViewModel(SessionSummary Summary, IReadOnlyList<PersonalRecord> Records, IReadOnlyList<PersonalRecord> FirstTimes, WorkoutKcal? Burned = null);

/// <param name="Report">The report of the last four weeks, for the charts the two pages share.</param>
public record ProgressViewModel(
    IReadOnlyList<ExerciseOption> Exercises,
    ExerciseOption? Selected,
    IReadOnlyList<E1rmPoint> E1rm,
    VolumeComparison Volume,
    Plate.Web.Features.Body.WeightChart Weight,
    IReadOnlyList<Plate.Web.Features.Body.CalorieDay> Calories,
    Plate.Web.Features.Food.WeekCard? Week,
    IReadOnlyList<Plate.Core.Analysis.Recommendation> Recommendations,
    Plate.Web.Features.Analysis.PeriodReport Report);

public record PlatesViewModel(int SessionExerciseId, decimal BarKg, decimal? TargetKg, PlateLoad? Load);

/// <param name="DefaultWorkingSets">The profile's default set count, used where an exercise leaves its own empty.</param>
/// <param name="DefaultRestSeconds">The profile's rest time, used where an exercise leaves its own empty.</param>
public record TemplateEditViewModel(WorkoutTemplate Template, IReadOnlyDictionary<int, UserExerciseSettings> Settings, int DefaultWorkingSets, int DefaultRestSeconds);

/// <param name="ProfileIncrementKg">The profile's weight increase, used while the exercise leaves its own empty.</param>
public record ExerciseSettingsFormViewModel(Exercise Exercise, UserExerciseSettings? Settings, decimal ProfileBarKg, decimal ProfileIncrementKg, string ReturnUrl);

/// <param name="Multi">Several can be picked at once (adding); Swap picks one.</param>
/// <param name="AlreadyIn">Exercises already in the template or session, marked "Added".</param>
/// <param name="AddTo">"template:{id}" or "session:{id}": where a custom exercise created from here goes.</param>
public record ExercisePickerViewModel(
    Plate.Core.Text.LocalText Title,
    string PostUrl,
    string BackUrl,
    IReadOnlyList<Exercise> Exercises,
    bool Multi = false,
    IReadOnlySet<int>? AlreadyIn = null,
    string? AddTo = null);

/// <summary>Reorder mode for a template's or a session's exercises.</summary>
public record ReorderViewModel(string PostUrl, string BackUrl, IReadOnlyList<(int Id, string Name)> Items);

/// <summary>A custom exercise's form: new (Id null) or existing. AddTo is where a new one goes after it is made.</summary>
/// <param name="Used">A workout or template has it, so it can be archived but not deleted.</param>
public record CustomExerciseViewModel(int? Id, string Name, Muscle PrimaryMuscle, Equipment Equipment, IReadOnlyList<Muscle> SecondaryMuscles, (string Kind, int Id)? AddTo, bool Used = false,
    ExerciseInfo? Info = null, string? PhotoUrl = null);

/// <summary>The part of an exercise's form about its kind and muscles.</summary>
/// <param name="ExactMet">The effort is a number, as in the library, instead of one of three words.</param>
public record ExerciseBodyViewModel(ExerciseCategory Category, decimal? Met, Muscle Primary, Equipment Equipment, IReadOnlyList<Muscle> Secondary, bool Used, bool ExactMet = false);

/// <summary>The part of an exercise's form with its video and photo.</summary>
public record ExerciseMediaViewModel(string? VideoUrl, string? PhotoUrl);

/// <summary>One amount in a food's form; its name is the field's too.</summary>
public record FoodAmountViewModel(string Name, string Label, decimal? Value, int Max, bool Required = true);

/// <summary>The form for an exercise of the shared library (SPEC 14.14): a new one without an id.</summary>
/// <param name="Used">Someone's workout or template has it, so it can be archived but not deleted.</param>
public record SharedExerciseViewModel(Exercise Exercise, bool Used, string? PhotoUrl);

/// <summary>The form for a shared food: a new one when <paramref name="Id"/> is null.</summary>
public record SharedFoodViewModel(int? Id, FoodSource Source, Plate.Web.Features.Admin.SharedFoodInput Food);

/// <summary>The links to the other pages of a list; nothing is shown when there is only one.</summary>
/// <param name="Url">The address of a page.</param>
public record PagerViewModel(int Number, int Pages, Func<int, string> Url);

/// <summary>Addresses of a list with what was searched for, so the next page and the way back show the same.</summary>
public static class ListUrls
{
    /// <summary>Empty filters and the first page are left out of the address.</summary>
    public static string For(string path, int page, params (string Name, string? Value)[] filters) =>
        path + Microsoft.AspNetCore.Http.QueryString.Create(filters
            .Append((Name: "page", Value: page > 1 ? page.ToString(System.Globalization.CultureInfo.InvariantCulture) : null))
            .Where(f => !string.IsNullOrEmpty(f.Value))
            .Select(f => KeyValuePair.Create(f.Name, f.Value)));

    /// <summary>A sort for the address: null for the usual one.</summary>
    public static string? Sort<T>(T sort) where T : struct, Enum => sort.Equals(default(T)) ? null : sort.ToString();
}

/// <summary>A page of the shared foods with what was searched for.</summary>
public record SharedFoodsViewModel(Plate.Web.Features.Admin.FoodQuery Query, Plate.Web.Features.Paged<FoodItem> Page)
{
    /// <summary>The address of another page of the same search.</summary>
    public string Url(int page) => ListUrls.For("/admin/foods", page,
        ("q", Query.Q), ("category", Query.Category?.ToString()), ("source", Query.Source?.ToString()), ("sort", ListUrls.Sort(Query.Sort)));
}

/// <summary>A page of Your foods with what was searched for.</summary>
public record OwnFoodsViewModel(string? Q, Plate.Web.Features.Food.FoodSort Sort, Plate.Web.Features.Paged<FoodItem> Page)
{
    /// <summary>The address of another page of the same search.</summary>
    public string Url(int page) => ListUrls.For("/settings/foods", page, ("q", Q), ("sort", ListUrls.Sort(Sort)));
}

/// <summary>A page of the training history.</summary>
public record HistoryViewModel(Plate.Web.Features.Training.HistorySort Sort, Plate.Web.Features.Paged<Plate.Web.Features.Training.HistoryItem> Page)
{
    /// <summary>The address of another page in the same order.</summary>
    public string Url(int page) => ListUrls.For("/train/history", page, ("sort", ListUrls.Sort(Sort)));
}

/// <summary>An exercise's page in the catalogue. ReturnUrl is the workout it was opened from.</summary>
public record ExerciseViewModel(Exercise Exercise, string? PhotoUrl, string? ReturnUrl);

/// <summary>One exercise's fields in the template editor.</summary>
public record TemplateExerciseFormViewModel(TemplateExercise Item, int DefaultWorkingSets, int DefaultRestSeconds);

public record AdminUnlockViewModel(string ReturnUrl, bool HasPasskey);

/// <summary>Settings' protein note with today's numbers; sent out of band after the profile saves itself.</summary>
public record ProteinNoteViewModel(UserProfile Profile, Plate.Web.Features.Food.DailyTargets? Targets, bool OutOfBand = false);

public record TemplateNameFormViewModel(int TemplateId, string Name);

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
    Plate.Web.Features.Food.DayLog? PreviousDay = null);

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
    int Shown = Plate.Web.Features.Food.FoodSearchSteps.First);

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
    IReadOnlyDictionary<int, Plate.Web.Features.Food.ReviewFood>? Foods = null, bool PendingEstimate = false)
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
    string? SearchQuery = null, FoodCategory? SearchCategory = null, ManualFoodFormModel? Manual = null, Plate.Core.Text.LocalText? Error = null);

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
/// <param name="ModelInfo">Null when the model isn't in the task's list (e.g. OpenRouter's list can't be loaded).</param>
/// <param name="Effort">The reasoning effort picked for the task, or null for the model's lowest.</param>
public record AiTaskStatus(Plate.Web.Integrations.AiTask Task, string Model, Plate.Web.Integrations.OpenRouterModel? ModelInfo, string? Effort = null);

public record OpenRouterStatus(Plate.Web.Integrations.OpenRouterKeyStatus Key, IReadOnlyList<AiTaskStatus> Tasks);

/// <param name="Models">Null when OpenRouter's model list can't be loaded.</param>
/// <param name="Effort">The reasoning effort picked for the task, or null for the model's lowest.</param>
/// <param name="CurrentInfo">The current model's catalog entry, with the efforts it takes; null when unknown.</param>
public record ModelPickerViewModel(Plate.Web.Integrations.AiTask Task, IReadOnlyList<Plate.Web.Integrations.OpenRouterModel>? Models, string Current,
    IReadOnlyDictionary<string, Plate.Core.Nutrition.ModelStats>? Accuracy = null, string? Effort = null, Plate.Web.Integrations.OpenRouterModel? CurrentInfo = null);

public record FeedbackFormViewModel(Plate.Web.Features.Feedback.ReportDraft Draft, Guid ClientId, string? TraceId, string? Page);

public record AdminDashboard(Plate.Web.Features.Feedback.Digest Digest, Plate.Web.Integrations.OpenRouterKeyStatus Key, IReadOnlyList<AiTaskStatus> Models,
    DateTimeOffset? UnlockEnds, int WaitingTrainers = 0);

/// <summary>A password reset link just made: the only time its link can be shown.</summary>
public record NewPasswordReset(int Id, string Name, string Email, string Link, DateTimeOffset ExpiresAt);

/// <summary>A page of the accounts with what was searched for, and the requests that wait for an answer.</summary>
public record AdminUsersPage(Plate.Web.Features.Admin.UserQuery Query, Plate.Web.Features.Paged<Plate.Web.Features.Admin.AdminUserRow> Users, NewPasswordReset? Created,
    IReadOnlyList<Plate.Web.Features.Programs.WaitingTrainerRequest> Waiting)
{
    /// <summary>The address of another page of the same search.</summary>
    public string Url(int page) => ListUrls.For("/admin/users", page, ("q", Query.Q), ("role", Query.Role?.ToString()), ("sort", ListUrls.Sort(Query.Sort)));
}

/// <summary>An invite just made: the only time its link can be shown.</summary>
public record NewInvite(int Id, string? Note, string Link);

public record AdminInvitesPage(List<Plate.Web.Features.Admin.InviteRow> Invites, NewInvite? Created);

public record AdminAuditRow(Plate.Web.Data.AdminAudit Entry, string? Email);

public record AdminFeedbackFilter(string Status, string Since, Plate.Core.Domain.FeedbackArea? Area, bool Ratings);

public record AdminFeedbackList(AdminFeedbackFilter Filter, IReadOnlyList<Plate.Web.Features.Feedback.FeedbackRow> Rows);

public record AdminParseList(bool Flagged, string Since, IReadOnlyList<Plate.Web.Features.Feedback.ParseRunDetail> Runs);

public record AdminErrorList(string Since, IReadOnlyList<Plate.Core.Domain.ErrorEvent> Errors);

public record AdminLabelList(string Since, bool Edited, bool Failed, IReadOnlyList<Plate.Web.Features.Feedback.LabelScanRow> Scans);

public record AdminEvalPage(Plate.Web.Features.Admin.EvalJob? Job, string ParserModel, string MatcherModel, bool HasKey,
    IReadOnlyList<Plate.Web.Integrations.OpenRouterModel> MatcherModels);
