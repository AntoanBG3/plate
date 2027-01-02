using System.IO.Compression;
using System.Text;
using Plate.Core.Domain;
using Plate.Core.Nutrition;
using Plate.Core.Training;
using Plate.Web.Data;
using Microsoft.EntityFrameworkCore;

namespace Plate.Web.Features.Export;

/// <summary>All of the current user's data as CSV files in a zip (SPEC section 7, Settings).</summary>
public class DataExport(AppDbContext db)
{
    // Excel only reads UTF-8 (and so Cyrillic) correctly when the file starts with a byte order mark.
    private static readonly UTF8Encoding Utf8WithBom = new(encoderShouldEmitUTF8Identifier: true);

    public async Task<byte[]> ZipAsync(CancellationToken ct)
    {
        using var stream = new MemoryStream();
        using (var zip = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
        {
            await FileAsync(zip, "profile.csv", ProfileAsync, ct);
            await FileAsync(zip, "bodyweight.csv", BodyweightAsync, ct);
            await FileAsync(zip, "workouts.csv", WorkoutsAsync, ct);
            await FileAsync(zip, "sets.csv", SetsAsync, ct);
            await FileAsync(zip, "templates.csv", TemplatesAsync, ct);
            await FileAsync(zip, "custom_exercises.csv", CustomExercisesAsync, ct);
            await FileAsync(zip, "food_days.csv", FoodDaysAsync, ct);
            await FileAsync(zip, "food_log.csv", FoodLogAsync, ct);
            await FileAsync(zip, "food_requests.csv", FoodRequestsAsync, ct);
            await FileAsync(zip, "maintenance_estimates.csv", EstimatesAsync, ct);
            await FileAsync(zip, "nutrition_targets.csv", NutritionTargetsAsync, ct);
            await FileAsync(zip, "weekly_summaries.csv", WeeklySummariesAsync, ct);
            await FileAsync(zip, "feedback.csv", FeedbackAsync, ct);
            await FileAsync(zip, "label_scans.csv", LabelScansAsync, ct);
            await FileAsync(zip, "private_foods.csv", PrivateFoodsAsync, ct);
            await FileAsync(zip, "saved_meals.csv", SavedMealsAsync, ct);
            await FileAsync(zip, "saved_meal_items.csv", SavedMealItemsAsync, ct);
            await FileAsync(zip, "exercise_settings.csv", ExerciseSettingsAsync, ct);
            await FileAsync(zip, "usual_foods.csv", UsualFoodsAsync, ct);
            await FileAsync(zip, "ai_calls.csv", AiCallsAsync, ct);
            await FileAsync(zip, "recipes.csv", RecipesAsync, ct);
            await FileAsync(zip, "recipe_ingredients.csv", RecipeIngredientsAsync, ct);
            await FileAsync(zip, "parse_runs.csv", ParseRunsAsync, ct);
            await FileAsync(zip, "onboarding_chats.csv", OnboardingChatsAsync, ct);
            await FileAsync(zip, "push_subscriptions.csv", PushSubscriptionsAsync, ct);
        }

        return stream.ToArray();
    }

    private static async Task FileAsync(ZipArchive zip, string name, Func<Csv, CancellationToken, Task> write, CancellationToken ct)
    {
        var entry = zip.CreateEntry(name, CompressionLevel.Optimal);
        await using var writer = new StreamWriter(entry.Open(), Utf8WithBom, bufferSize: 32 * 1024);
        var csv = new Csv(writer);
        await write(csv, ct);
        await csv.FlushAsync(ct);
    }

    private async Task ProfileAsync(Csv csv, CancellationToken ct)
    {
        csv.Row("display_name", "time_zone", "sex", "height_cm", "birth_year", "initial_maintenance_kcal",
            "goal", "target_rate_percent_per_week", "protein_g_per_kg", "default_weight_increment_kg", "default_working_sets", "default_rest_seconds",
            "activity_level", "language", "theme", "cut_started_on", "diet_break_until",
            "cut_check_dismissed_until", "bar_weight_kg", "plates_kg", "changelog_seen_at_utc", "onboarded_at_utc",
            "last_diet_break_started_on", "last_diet_break_ended_on", "goal_weight_kg", "goal_changed_on",
            "weigh_in_reminder", "weigh_in_reminder_time", "weigh_in_reminder_days", "weigh_in_reminded_on", "rest_alerts", "hidden_features", "effort_scale");
        await foreach (var p in db.Profiles.AsNoTracking().AsAsyncEnumerable().WithCancellation(ct))
        {
            await csv.RowAsync([p.DisplayName, p.TimeZoneId, p.Sex?.ToString(), p.HeightCm, p.BirthYear, p.InitialMaintenanceKcal,
                p.Goal.ToString(), p.TargetRatePercentPerWeek, p.ProteinGramsPerKg, p.DefaultWeightIncrementKg, p.DefaultWorkingSets, p.DefaultRestSeconds,
                p.ActivityLevel, p.Language, p.Theme, p.CutStartedOn, p.DietBreakUntil,
                p.CutCheckDismissedUntil, p.BarWeightKg, string.Join(";", p.PlatesKg.Select(kg => kg.ToString("G29", System.Globalization.CultureInfo.InvariantCulture))),
                p.ChangelogSeenAt, p.OnboardedAt, p.LastDietBreakStartedOn, p.LastDietBreakEndedOn, p.GoalWeightKg, p.GoalChangedOn,
                p.WeighInReminder, p.WeighInReminderTime.ToString("HH:mm", System.Globalization.CultureInfo.InvariantCulture), p.WeighInReminderDays.ToString(), p.WeighInRemindedOn, p.RestAlerts, (int)p.HiddenFeatures, p.EffortScale], ct);
        }
    }

    /// <summary>Without the addresses and keys: whoever has them could send notifications to the browser.</summary>
    private async Task PushSubscriptionsAsync(Csv csv, CancellationToken ct)
    {
        csv.Row("added_at_utc", "push_service");
        await foreach (var s in db.PushSubscriptions.AsNoTracking().OrderBy(s => s.Id).AsAsyncEnumerable().WithCancellation(ct))
        {
            await csv.RowAsync([s.CreatedAt, new Uri(s.Endpoint).Host], ct);
        }
    }

    private async Task BodyweightAsync(Csv csv, CancellationToken ct)
    {
        csv.Row("date", "weight_kg", "waist_cm");
        await foreach (var b in db.Bodyweights.AsNoTracking().OrderBy(b => b.Date).AsAsyncEnumerable().WithCancellation(ct))
        {
            await csv.RowAsync([b.Date, b.WeightKg, b.WaistCm], ct);
        }
    }

    private async Task WorkoutsAsync(Csv csv, CancellationToken ct)
    {
        csv.Row("workout_id", "template", "started_at_utc", "ended_at_utc", "notes");
        var sessions = db.Sessions.AsNoTracking()
            .OrderBy(s => s.StartedAt)
            .Select(s => new { s.Id, Template = s.Template == null ? null : s.Template.Name, s.StartedAt, s.EndedAt, s.Notes })
            .AsAsyncEnumerable().WithCancellation(ct);
        await foreach (var s in sessions)
        {
            await csv.RowAsync([s.Id, s.Template, s.StartedAt, s.EndedAt, s.Notes], ct);
        }
    }

    private async Task SetsAsync(Csv csv, CancellationToken ct)
    {
        csv.Row("workout_id", "exercise", "exercise_order", "superset_group", "set_number", "warmup", "weight_kg", "reps", "rpe", "completed_at_utc", "seconds", "reps_right", "effective_weight_kg");
        var sets = db.Sets.AsNoTracking()
            .OrderBy(s => s.SessionExercise.Session.StartedAt)
            .ThenBy(s => s.SessionExercise.SortOrder)
            .ThenBy(s => s.SetNumber)
            .Select(s => new
            {
                s.SessionExercise.SessionId,
                Exercise = s.SessionExercise.Exercise.Name,
                s.SessionExercise.SortOrder,
                s.SessionExercise.SupersetGroup,
                s.SetNumber,
                s.IsWarmup,
                s.WeightKg,
                s.Reps,
                s.Rpe,
                s.CompletedAt,
                s.Seconds, s.RepsRight,
                Set = new LoggedSet(s.WeightKg, s.Reps, s.IsWarmup, s.Seconds, s.Rpe, s.RepsRight,
                    new LoadRules(s.SessionExercise.BodyweightShare, s.SessionExercise.BodyweightKg, s.SessionExercise.IsAssisted,
                        s.SessionExercise.DumbbellLoad, s.SessionExercise.IsUnilateral)),
            })
            .AsAsyncEnumerable().WithCancellation(ct);
        await foreach (var s in sets)
        {
            await csv.RowAsync([s.SessionId, s.Exercise, s.SortOrder, s.SupersetGroup, s.SetNumber, s.IsWarmup, s.WeightKg, s.Reps, s.Rpe, s.CompletedAt, s.Seconds, s.RepsRight, EffectiveLoad.For(s.Set)], ct);
        }
    }

    private async Task TemplatesAsync(Csv csv, CancellationToken ct)
    {
        csv.Row("template", "archived", "exercise", "exercise_order", "superset_group", "working_sets", "rep_min", "rep_max", "rest_seconds");
        var templates = await db.Templates.AsNoTracking()
            .Include(t => t.Exercises.OrderBy(e => e.SortOrder)).ThenInclude(e => e.Exercise)
            .OrderBy(t => t.SortOrder).ToListAsync(ct);
        foreach (var template in templates)
        {
            if (template.Exercises.Count == 0)
            {
                await csv.RowAsync([template.Name, template.IsArchived, null, null, null, null, null, null, null], ct);
            }
            foreach (var item in template.Exercises)
            {
                await csv.RowAsync([template.Name, template.IsArchived, item.Exercise.Name, item.SortOrder, item.SupersetGroup, item.WorkingSets,
                    item.RepMin, item.RepMax, item.RestSeconds], ct);
            }
        }
    }

    private async Task CustomExercisesAsync(Csv csv, CancellationToken ct)
    {
        csv.Row("name", "primary_muscle", "secondary_muscles", "equipment", "archived", "exercise_id", "timed", "bodyweight_share", "assisted", "unilateral", "dumbbell_load");
        await foreach (var e in db.Exercises.AsNoTracking().Where(e => e.OwnerUserId != null).OrderBy(e => e.Name).AsAsyncEnumerable().WithCancellation(ct))
        {
            await csv.RowAsync([e.Name, e.PrimaryMuscle.ToString(), string.Join(';', e.SecondaryMuscles), e.Equipment.ToString(), e.IsArchived, e.Id, e.IsTimed, e.BodyweightShare, e.IsAssisted, e.IsUnilateral, e.DumbbellLoad], ct);
        }
    }

    private async Task PrivateFoodsAsync(Csv csv, CancellationToken ct)
    {
        csv.Row("food_item_id", "name", "name_bg", "brand", "barcode", "kcal_per_100g", "protein_per_100g",
            "carbs_per_100g", "fat_per_100g", "fiber_per_100g", "saturated_fat_per_100g", "default_serving_g", "source", "unit", "category");
        await foreach (var f in db.FoodItems.AsNoTracking().Where(f => f.OwnerUserId != null).OrderBy(f => f.Id).AsAsyncEnumerable().WithCancellation(ct))
        {
            await csv.RowAsync([f.Id, f.Name, f.NameBg, f.Brand, f.Barcode, f.KcalPer100g, f.ProteinPer100g, f.CarbsPer100g,
                f.FatPer100g, f.FiberPer100g, f.SaturatedFatPer100g, f.DefaultServingGrams, f.Source, UnitName(f.Unit), f.Category], ct);
        }
    }

    /// <summary>"g" or "ml": what the amount ("grams") and the per-100 values of a row count in (SPEC 4).</summary>
    private static string UnitName(FoodUnit unit) => unit == FoodUnit.Millilitres ? "ml" : "g";

    private async Task AiCallsAsync(Csv csv, CancellationToken ct)
    {
        csv.Row("at_utc", "task", "model", "input_tokens", "output_tokens", "cost_usd", "duration_ms", "failed");
        await foreach (var c in db.AiCalls.AsNoTracking().OrderBy(c => c.At).ThenBy(c => c.Id).AsAsyncEnumerable().WithCancellation(ct))
        {
            // numeric(12,8) reads back with trailing zeros; the dollars are written as OpenRouter gave them.
            await csv.RowAsync([c.At, c.Task, c.Model, c.InputTokens, c.OutputTokens, c.Cost?.ToString("0.########", System.Globalization.CultureInfo.InvariantCulture), c.DurationMs, c.Failed], ct);
        }
    }

    /// <summary>Recipes by their food's id; the food itself, with the values per 100 g, is in private_foods.csv.</summary>
    private async Task RecipesAsync(Csv csv, CancellationToken ct)
    {
        csv.Row("food_item_id", "name", "weight_when_cooked_g", "updated_at_utc");
        var recipes = db.Recipes.AsNoTracking()
            .OrderBy(r => r.FoodItemId)
            .Select(r => new { r.FoodItemId, r.FoodItem.Name, r.YieldGrams, r.UpdatedAt })
            .AsAsyncEnumerable().WithCancellation(ct);
        await foreach (var r in recipes)
        {
            await csv.RowAsync([r.FoodItemId, r.Name, r.YieldGrams, r.UpdatedAt], ct);
        }
    }

    private async Task RecipeIngredientsAsync(Csv csv, CancellationToken ct)
    {
        csv.Row("recipe_food_item_id", "position", "food_item_id", "description", "grams", "kcal_per_100g", "protein_per_100g",
            "carbs_per_100g", "fat_per_100g", "fiber_per_100g", "saturated_fat_per_100g");
        var ingredients = db.RecipeIngredients.AsNoTracking()
            .OrderBy(i => i.RecipeFoodItemId).ThenBy(i => i.SortOrder)
            .AsAsyncEnumerable().WithCancellation(ct);
        await foreach (var i in ingredients)
        {
            await csv.RowAsync([i.RecipeFoodItemId, i.SortOrder, i.FoodItemId, i.Description, i.Grams, i.KcalPer100g, i.ProteinPer100g,
                i.CarbsPer100g, i.FatPer100g, i.FiberPer100g, i.SaturatedFatPer100g], ct);
        }
    }

    private async Task SavedMealsAsync(Csv csv, CancellationToken ct)
    {
        csv.Row("saved_meal_id", "name", "created_at_utc");
        await foreach (var m in db.SavedMeals.AsNoTracking().OrderBy(m => m.Id).AsAsyncEnumerable().WithCancellation(ct))
        {
            await csv.RowAsync([m.Id, m.Name, m.CreatedAt], ct);
        }
    }

    private async Task SavedMealItemsAsync(Csv csv, CancellationToken ct)
    {
        csv.Row("saved_meal_id", "position", "food_item_id", "description", "grams", "kcal", "protein_g",
            "carbs_g", "fat_g", "fiber_g", "saturated_fat_g", "source", "unit", "status");
        var items = db.SavedMealItems.AsNoTracking()
            .OrderBy(i => i.SavedMealId).ThenBy(i => i.SortOrder).ThenBy(i => i.Id)
            .AsAsyncEnumerable().WithCancellation(ct);
        await foreach (var i in items)
        {
            await csv.RowAsync([i.SavedMealId, i.SortOrder, i.FoodItemId, i.Description, i.Grams, i.Kcal, i.ProteinG, i.CarbsG,
                i.FatG, i.FiberG, i.SaturatedFatG, i.Source, UnitName(i.Unit), i.Status], ct);
        }
    }

    private async Task ExerciseSettingsAsync(Csv csv, CancellationToken ct)
    {
        csv.Row("exercise_id", "exercise", "note", "bar_weight_kg", "weight_increment_kg", "dumbbell_load", "one_sided");
        var settings = (from s in db.ExerciseSettings.AsNoTracking()
                        join e in db.Exercises.AsNoTracking() on s.ExerciseId equals e.Id
                        orderby s.ExerciseId
                        select new { s.ExerciseId, e.Name, s.Note, s.BarWeightKg, s.WeightIncrementKg, s.DumbbellLoad, s.OneSided })
            .AsAsyncEnumerable().WithCancellation(ct);
        await foreach (var s in settings)
        {
            await csv.RowAsync([s.ExerciseId, s.Name, s.Note, s.BarWeightKg, s.WeightIncrementKg, s.DumbbellLoad, s.OneSided], ct);
        }
    }

    private async Task FoodDaysAsync(Csv csv, CancellationToken ct)
    {
        csv.Row("date", "incomplete", "note");
        await foreach (var day in db.FoodDays.AsNoTracking().OrderBy(d => d.Date).AsAsyncEnumerable().WithCancellation(ct))
            await csv.RowAsync([day.Date, day.Incomplete, day.Note], ct);
    }

    private async Task FoodLogAsync(Csv csv, CancellationToken ct)
    {
        csv.Row("date", "meal", "description", "status", "grams", "kcal", "protein_g", "carbs_g", "fat_g", "fiber_g", "saturated_fat_g", "source", "ai_model", "match_model", "created_at_utc", "unit", "parse_run_id", "parse_item_index");
        var entries = db.FoodLog.AsNoTracking().OrderBy(e => e.Date).ThenBy(e => e.CreatedAt).AsAsyncEnumerable().WithCancellation(ct);
        await foreach (var e in entries)
        {
            await csv.RowAsync([e.Date, e.Meal.ToString(), e.Description, e.Status, e.Grams, e.Kcal, e.ProteinG, e.CarbsG, e.FatG, e.FiberG, e.SaturatedFatG, e.Source.ToString(), e.AiModel, e.MatchModel, e.CreatedAt, UnitName(e.Unit), e.ParseRunId, e.ParseItemIndex], ct);
        }
    }

    private async Task FoodRequestsAsync(Csv csv, CancellationToken ct)
    {
        csv.Row("request_id", "created_at_utc", "redirect");
        await foreach (var request in db.FoodLogRequests.AsNoTracking().OrderBy(x => x.CreatedAt).ThenBy(x => x.RequestId).AsAsyncEnumerable().WithCancellation(ct))
        {
            await csv.RowAsync([request.RequestId, request.CreatedAt, request.Location], ct);
        }
    }

    private async Task EstimatesAsync(Csv csv, CancellationToken ct)
    {
        csv.Row("calculated_on", "method", "maintenance_kcal", "target_kcal", "target_protein_g", "trend_weight_kg", "days_of_data", "logging_completeness", "low_confidence");
        await foreach (var e in db.MaintenanceEstimates.AsNoTracking().OrderBy(e => e.CalculatedOn).AsAsyncEnumerable().WithCancellation(ct))
        {
            await csv.RowAsync([e.CalculatedOn, e.Method.ToString(), e.EstimatedTdeeKcal, e.TargetKcal, e.TargetProteinG, e.TrendWeightKg, e.DaysOfData, e.LoggingCompleteness, e.LowConfidence], ct);
        }
    }

    private async Task NutritionTargetsAsync(Csv csv, CancellationToken ct)
    {
        csv.Row("date", "values");
        await foreach (var day in db.NutritionTargetDays.AsNoTracking().OrderBy(x => x.Date).AsAsyncEnumerable().WithCancellation(ct))
        {
            await csv.RowAsync([day.Date, day.Values], ct);
        }
    }

    private async Task WeeklySummariesAsync(Csv csv, CancellationToken ct)
    {
        csv.Row("week_start", "summary", "tips", "motivation", "language", "model", "created_at_utc");
        await foreach (var s in db.WeeklySummaries.AsNoTracking().OrderBy(s => s.WeekStart).AsAsyncEnumerable().WithCancellation(ct))
        {
            await csv.RowAsync([s.WeekStart, s.Summary, string.Join(" | ", s.Tips), s.Motivation, s.Language.ToString(), s.Model, s.CreatedAt], ct);
        }
    }

    /// <summary>The user's own reports and ratings with their status and reply; screenshots are left out.</summary>
    private async Task FeedbackAsync(Csv csv, CancellationToken ct)
    {
        csv.Row("created_at_utc", "source", "kind", "area", "rating", "reasons", "message", "status", "reply");
        var items = db.Feedback.AsNoTracking()
            .OrderBy(f => f.CreatedAt)
            .Select(f => new { f.CreatedAt, f.Source, f.Kind, f.Area, f.Rating, f.Reasons, f.Message, f.Status, f.Reply })
            .AsAsyncEnumerable().WithCancellation(ct);
        await foreach (var f in items)
        {
            await csv.RowAsync([f.CreatedAt, f.Source.ToString(), f.Kind.ToString(), f.Area.ToString(), f.Rating?.ToString(),
                f.Reasons == Plate.Core.Domain.ParseReason.None ? null : f.Reasons.ToString(), f.Message, f.Status.ToString(), f.Reply], ct);
        }
    }

    /// <summary>Which food the account means by words it types (SPEC 6.1).</summary>
    private async Task UsualFoodsAsync(Csv csv, CancellationToken ct)
    {
        csv.Row("phrase", "food_item_id", "food", "last_used_at_utc");
        var rows = (from u in db.UsualFoods.AsNoTracking()
                    join f in db.FoodItems.AsNoTracking() on u.FoodItemId equals f.Id
                    orderby u.Phrase
                    select new { u.Phrase, u.FoodItemId, f.Name, u.LastUsedAt })
            .AsAsyncEnumerable().WithCancellation(ct);
        await foreach (var r in rows)
        {
            await csv.RowAsync([r.Phrase, r.FoodItemId, r.Name, r.LastUsedAt], ct);
        }
    }

    /// <summary>What the label model read and what was saved; the photos stay out (SPEC 11).</summary>
    private async Task LabelScansAsync(Csv csv, CancellationToken ct)
    {
        csv.Row("created_at_utc", "model", "latency_ms", "error", "edited", "values", "saved");
        var scans = db.LabelScans.AsNoTracking()
            .OrderBy(s => s.CreatedAt)
            .Select(s => new { s.CreatedAt, s.Model, s.LatencyMs, s.Error, s.Edited, s.Values, s.Saved })
            .AsAsyncEnumerable().WithCancellation(ct);
        await foreach (var s in scans)
        {
            await csv.RowAsync([s.CreatedAt, s.Model, s.LatencyMs, s.Error, s.Edited, s.Values, s.Saved], ct);
        }
    }

    /// <summary>Every text parse with what was suggested and, once confirmed, what was saved; food_log.csv points here by parse_run_id (SPEC 11).</summary>
    private async Task ParseRunsAsync(Csv csv, CancellationToken ct)
    {
        csv.Row("parse_run_id", "created_at_utc", "text", "ai_model", "match_model", "parser_ms", "match_ms", "namer_ms", "estimate_ms",
            "total_ms", "parser_error", "parsed", "resolved", "saved", "corrections", "confirmed_at_utc", "from_photo");
        await foreach (var r in db.ParseRuns.AsNoTracking().OrderBy(r => r.CreatedAt).ThenBy(r => r.Id).AsAsyncEnumerable().WithCancellation(ct))
        {
            await csv.RowAsync([r.Id, r.CreatedAt, r.Text, r.AiModel, r.MatchModel, r.ParserMs, r.MatchMs, r.NamerMs, r.EstimateMs,
                r.TotalMs, r.ParserError, r.Parsed, r.Resolved, r.Saved, r.Corrections == ParseCorrection.None ? null : r.Corrections.ToString(), r.ConfirmedAt, r.FromPhoto], ct);
        }
    }

    /// <summary>The setup chat if one is in progress (SPEC 6.4); it is deleted when the user finishes or skips, so most accounts have none.</summary>
    private async Task OnboardingChatsAsync(Csv csv, CancellationToken ct)
    {
        csv.Row("updated_at_utc", "model", "turns", "draft", "messages", "rejected", "quick_replies");
        await foreach (var c in db.OnboardingChats.AsNoTracking().OrderBy(c => c.UpdatedAt).AsAsyncEnumerable().WithCancellation(ct))
        {
            await csv.RowAsync([c.UpdatedAt, c.Model, c.Turns, c.Draft, c.Messages, c.Rejected, c.QuickReplies], ct);
        }
    }
}
