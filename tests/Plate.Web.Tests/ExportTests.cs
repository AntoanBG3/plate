using System.IO.Compression;
using System.Text;
using Microsoft.EntityFrameworkCore;
using FluentAssertions;
using Plate.Core.Domain;
using Plate.Core.Nutrition;
using Plate.Web.Data;
using Plate.Web.Features.Export;
using Plate.Web.Features.Food;

namespace Plate.Web.Tests;

public class CsvTests
{
    [Fact]
    public void Quotes_fields_with_commas_quotes_and_newlines() =>
        new Csv("a", "b").Row("x, y", "say \"hi\"\nthen").ToString()
            .Should().Be("a,b\r\n\"x, y\",\"say \"\"hi\"\"\nthen\"\r\n");

    [Fact]
    public void Writes_numbers_and_dates_in_invariant_culture()
    {
        var previous = Thread.CurrentThread.CurrentCulture;
        Thread.CurrentThread.CurrentCulture = new System.Globalization.CultureInfo("bg-BG");
        try
        {
            new Csv("n").Row(82.45m, new DateOnly(2026, 10, 2), new DateTimeOffset(2026, 10, 2, 9, 5, 0, TimeSpan.FromHours(3)), null, true)
                .ToString().Should().EndWith("82.45,2026-10-02,2026-10-02T06:05:00Z,,true\r\n");
        }
        finally
        {
            Thread.CurrentThread.CurrentCulture = previous;
        }
    }

    [Theory]
    [InlineData("=HYPERLINK(\"x\")", "\"'=HYPERLINK(\"\"x\"\")\"")]
    [InlineData("+1", "'+1")]
    [InlineData("-cmd", "'-cmd")]
    [InlineData("@sum", "'@sum")]
    public void Defuses_text_that_a_spreadsheet_would_run_as_a_formula(string text, string cell) =>
        new Csv("x").Row(text).ToString().Should().Be($"x\r\n{cell}\r\n");

    [Fact]
    public void Leaves_negative_numbers_alone() =>
        new Csv("x").Row(-1.5m).ToString().Should().Be("x\r\n-1.5\r\n");

    private sealed class CountingStringWriter : StringWriter
    {
        public int WriteCalls { get; private set; }

        public override Task WriteAsync(StringBuilder? value, CancellationToken cancellationToken = default)
        {
            WriteCalls++;
            return base.WriteAsync(value, cancellationToken);
        }
    }

    [Fact]
    public async Task Streams_rows_across_multiple_flush_boundaries_identically_to_in_memory_csv()
    {
        var expected = new Csv("id", "text", "amount", "date", "flag");
        await using var writer = new CountingStringWriter();
        var streamed = new Csv(writer, "id", "text", "amount", "date", "flag");
        var day = new DateOnly(2026, 10, 1);

        // Cross multiple 16 KB flush boundaries with Cyrillic, commas, quotes, newlines and formula prefixes.
        for (var i = 0; i < 600; i++)
        {
            object?[] cells =
            [
                i,
                i % 5 == 0 ? $"=Баница \"{i}\", парче\nред 2" : $"Кисело мляко, {i}, с мед и орехи",
                i % 3 == 0 ? null : 12.345m + i,
                day.AddDays(i % 30),
                i % 2 == 0,
            ];
            expected.Row(cells);
            await streamed.RowAsync(cells);
        }

        // Also verify a single row wider than the flush threshold flushes cleanly.
        object?[] wide = [999, new string('я', Csv.FlushThreshold + 100), 1.5m, day, true];
        expected.Row(wide);
        await streamed.RowAsync(wide);

        writer.WriteCalls.Should().BeGreaterThanOrEqualTo(3, "large output must flush incrementally during streaming");

        await streamed.FlushAsync();
        await streamed.FlushAsync(); // second flush on empty buffer is a no-op

        writer.ToString().Should().Be(expected.ToString());
    }

    [Fact]
    public async Task Empty_streamed_csv_writes_header_on_flush()
    {
        await using var writer = new CountingStringWriter();
        var csv = new Csv(writer, "a", "b");

        await csv.FlushAsync();

        writer.WriteCalls.Should().Be(1);
        writer.ToString().Should().Be("a,b\r\n");
    }
}

public class ExportTests(PostgresFixture fixture) : IClassFixture<PostgresFixture>
{
    [Fact]
    public async Task Zip_has_a_csv_per_kind_of_data_in_utf8_with_bom()
    {
        await using var s = new UserScope(fixture, await fixture.CreateUserAsync());
        await s.Bodyweights.SetAsync(new DateOnly(2026, 10, 1), 82.4m, default);
        s.Db.Bodyweights.Add(new BodyweightEntry { UserId = s.UserId, Date = new DateOnly(2026, 10, 2), WeightKg = 82.1m, WaistCm = 88.5m });
        (await s.Db.Profiles.SingleAsync()).GoalWeightKg = 78.5m;
        s.Db.FoodLog.Add(new FoodLogEntry
        {
            UserId = s.UserId, Date = new DateOnly(2026, 10, 1), Meal = Meal.Breakfast, Description = "Баница, 2 парчета",
            Grams = 200, Kcal = 640, ProteinG = 20, CarbsG = 60, FatG = 35, Source = EntrySource.Ai, AiModel = "test", MatchModel = "sample/decider-1.13-20260917", CreatedAt = DateTimeOffset.UtcNow,
        });
        await s.Db.SaveChangesAsync();

        var files = Unzip(await new DataExport(s.Db).ZipAsync(default));

        files.Keys.Should().BeEquivalentTo(
            "profile.csv", "bodyweight.csv", "workouts.csv", "sets.csv", "templates.csv",
            "custom_exercises.csv", "food_days.csv", "food_log.csv", "food_requests.csv", "maintenance_estimates.csv", "nutrition_targets.csv", "weekly_summaries.csv", "feedback.csv", "label_scans.csv", "usual_foods.csv",
            "private_foods.csv", "saved_meals.csv", "saved_meal_items.csv", "exercise_settings.csv", "ai_calls.csv", "recipes.csv", "recipe_ingredients.csv", "parse_runs.csv", "onboarding_chats.csv", "push_subscriptions.csv");
        files["profile.csv"].Should().Contain(",goal_weight_kg,goal_changed_on,weigh_in_reminder,weigh_in_reminder_time,weigh_in_reminder_days,weigh_in_reminded_on,rest_alerts,hidden_features,effort_scale\r\n").And.EndWith(",78.5,,false,07:30,All,,true,2,Rpe\r\n");
        files["bodyweight.csv"].Should().Be("date,weight_kg,waist_cm\r\n2026-10-01,82.4,\r\n2026-10-02,82.1,88.5\r\n");
        files["food_log.csv"].Should().StartWith("date,meal,description,status,grams,kcal,protein_g,carbs_g,fat_g,fiber_g,saturated_fat_g,source,ai_model,match_model,created_at_utc,unit,parse_run_id,parse_item_index\r\n");
        files["food_log.csv"].Should().Contain("2026-10-01,Breakfast,\"Баница, 2 парчета\",,200,640,20,60,35,,,Ai,test,sample/decider-1.13-20260917,");
    }

    [Fact]
    public async Task Exports_the_owners_food_meal_and_equipment_settings_with_their_ids()
    {
        async Task<(int Food, int Meal, int Exercise)> Seed(UserScope owner, string name)
        {
            var food = new FoodItem { OwnerUserId = owner.UserId, Name = name, ProteinPer100g = 12 };
            owner.Db.FoodItems.Add(food);
            await owner.Db.SaveChangesAsync();
            var meal = new SavedMeal { UserId = owner.UserId, Name = name, CreatedAt = DateTimeOffset.UtcNow,
                Items = [new SavedMealItem { FoodItemId = food.Id, Description = name, Grams = 125, ProteinG = 15 }] };
            owner.Db.SavedMeals.Add(meal);
            var exercise = await owner.Db.Exercises.FirstAsync(e => e.Name == "Bench press");
            owner.Db.ExerciseSettings.Add(new UserExerciseSettings { UserId = owner.UserId, ExerciseId = exercise.Id, Note = name, BarWeightKg = 15, WeightIncrementKg = 1.25m });
            await owner.Db.SaveChangesAsync();
            return (food.Id, meal.Id, exercise.Id);
        }
        await using var mine = new UserScope(fixture, await fixture.CreateUserAsync());
        await using var other = new UserScope(fixture, await fixture.CreateUserAsync());
        var ids = await Seed(mine, "My item");
        await Seed(other, "Someone else's item");

        var files = Unzip(await new DataExport(mine.Db).ZipAsync(default));
        files["private_foods.csv"].Should().Contain($"{ids.Food},My item");
        files["saved_meals.csv"].Should().Contain($"{ids.Meal},My item");
        files["saved_meal_items.csv"].Should().Contain($"{ids.Meal},0,{ids.Food},My item,125,0,15");
        files["exercise_settings.csv"].Should().StartWith("exercise_id,exercise,note,bar_weight_kg,weight_increment_kg,dumbbell_load,one_sided\r\n")
            .And.Contain($"{ids.Exercise},Bench press,My item,15,1.25");
        string.Concat(files.Values).Should().NotContain("Someone else's item");
        files["profile.csv"].Should().Contain("activity_level").And.Contain("default_working_sets").And.Contain("default_rest_seconds");
    }

    [Fact]
    public async Task Label_scans_are_exported_without_their_photos()
    {
        await using var s = new UserScope(fixture, await fixture.CreateUserAsync());
        s.Db.LabelScans.Add(new LabelScan
        {
            UserId = s.UserId, CreatedAt = new DateTimeOffset(2026, 10, 7, 8, 0, 0, TimeSpan.Zero), Model = "test/label", LatencyMs = 1234, Edited = true,
            Values = """{"kcal":62}""", Saved = """{"kcalPer100g":64}""",
            Photos = [new LabelScanPhoto { ContentType = "image/jpeg", Bytes = "PHOTOBYTES"u8.ToArray() }],
        });
        await s.Db.SaveChangesAsync();

        var csv = Unzip(await new DataExport(s.Db).ZipAsync(default))["label_scans.csv"];

        csv.Should().StartWith("created_at_utc,model,latency_ms,error,edited,values,saved\r\n");
        // jsonb comes back reformatted, so the JSON columns are checked by content.
        csv.Should().Contain("2026-10-07T08:00:00Z,test/label,1234,,true,").And.Contain("kcalPer100g").And.NotContain("PHOTOBYTES");
    }

    [Fact]
    public async Task Usual_foods_are_exported()
    {
        await using var s = new UserScope(fixture, await fixture.CreateUserAsync());
        var food = (await s.Foods.SearchAsync("banana", 1, 0.3, default)).Single();
        s.Db.UsualFoods.Add(new UsualFood { UserId = s.UserId, Phrase = "банан", FoodItemId = food.Id, LastUsedAt = DateTimeOffset.UtcNow });
        await s.Db.SaveChangesAsync();

        var files = Unzip(await new DataExport(s.Db).ZipAsync(default));

        files["usual_foods.csv"].Should().StartWith("phrase,food_item_id,food,last_used_at_utc\r\n")
            .And.Contain($"банан,{food.Id},");
    }

    [Fact]
    public async Task Ai_calls_are_exported_without_any_text()
    {
        await using var s = new UserScope(fixture, await fixture.CreateUserAsync());
        s.Db.AiCalls.Add(new AiCall { UserId = s.UserId, At = new DateTimeOffset(2026, 11, 22, 9, 0, 0, TimeSpan.Zero), Task = "parser", Model = "meta/muse-ember", InputTokens = 446, OutputTokens = 168, Cost = 0.0001286m, DurationMs = 2398 });
        await s.Db.SaveChangesAsync();

        var csv = Unzip(await new DataExport(s.Db).ZipAsync(default))["ai_calls.csv"];

        csv.Should().Be("at_utc,task,model,input_tokens,output_tokens,cost_usd,duration_ms,failed\r\n2026-11-22T09:00:00Z,parser,meta/muse-ember,446,168,0.0001286,2398,false\r\n");
    }

    [Fact]
    public async Task Recipes_and_their_ingredients_are_exported_and_only_the_accounts_own()
    {
        await using var s = new UserScope(fixture, await fixture.CreateUserAsync());
        await using var other = new UserScope(fixture, await fixture.CreateUserAsync());
        RecipeService Recipes(UserScope u) => new(u.Db, new FixedCurrentUser(u.UserId), TimeProvider.System, new Plate.Web.Integrations.FakeFoodParser(), u.Matcher, u.Foods);
        var food = await Recipes(s).SaveAsync(null, "Леща чорба", 1800, [new("Леща", 300, null, new Per100g(352, 25, 60, 1)), new("Вода", 1500, null, new Per100g(0, 0, 0, 0))], default);
        await Recipes(other).SaveAsync(null, "Not mine", null, [new("x", 100, null, new Per100g(100, 1, 1, 1))], default);

        var files = Unzip(await new DataExport(s.Db).ZipAsync(default));

        files["recipes.csv"].Should().StartWith("food_item_id,name,weight_when_cooked_g,updated_at_utc\r\n").And.Contain($"{food.Id},Леща чорба,1800,").And.NotContain("Not mine");
        files["recipe_ingredients.csv"].Should().Contain($"{food.Id},0,,Леща,300,352,25,60,1,,").And.Contain($"{food.Id},1,,Вода,1500,0,0,0,0,,");
        files["private_foods.csv"].Should().Contain($"{food.Id},Леща чорба,").And.Contain(",Recipe");
    }

    [Fact]
    public async Task Parse_runs_and_the_onboarding_chat_are_exported_and_only_the_accounts_own()
    {
        await using var s = new UserScope(fixture, await fixture.CreateUserAsync());
        await using var other = new UserScope(fixture, await fixture.CreateUserAsync());
        var confirmedAt = new DateTimeOffset(2026, 11, 22, 9, 1, 0, TimeSpan.Zero);
        s.Db.ParseRuns.Add(new ParseRun
        {
            UserId = s.UserId, CreatedAt = new DateTimeOffset(2026, 11, 22, 9, 0, 0, TimeSpan.Zero), Text = "two eggs, a banana", AiModel = "meta/muse-ember", MatchModel = "test/match",
            ParserMs = 2398, MatchMs = 310, NamerMs = 120, TotalMs = 3000, Parsed = """[{"name":"egg"}]""", Resolved = """[{"food":"Egg"}]""", Saved = """[{"grams":100}]""",
            Corrections = ParseCorrection.GramsChanged | ParseCorrection.MatchChanged, ConfirmedAt = confirmedAt,
        });
        s.Db.OnboardingChats.Add(new OnboardingChat
        {
            UserId = s.UserId, UpdatedAt = new DateTimeOffset(2026, 12, 1, 8, 0, 0, TimeSpan.Zero), Model = "test/chat", Turns = 3,
            Draft = """{"heightCm":180}""", Messages = """[{"text":"Hello my own chat"}]""", Rejected = "[]", QuickReplies = """["Skip"]""",
        });
        other.Db.ParseRuns.Add(new ParseRun { UserId = other.UserId, CreatedAt = DateTimeOffset.UtcNow, Text = "someone else's parse" });
        other.Db.OnboardingChats.Add(new OnboardingChat { UserId = other.UserId, UpdatedAt = DateTimeOffset.UtcNow, Messages = """[{"text":"someone else's chat"}]""" });
        await s.Db.SaveChangesAsync();
        await other.Db.SaveChangesAsync();
        var runId = await s.Db.ParseRuns.Select(r => r.Id).SingleAsync();

        var files = Unzip(await new DataExport(s.Db).ZipAsync(default));

        var runs = files["parse_runs.csv"];
        runs.Should().StartWith("parse_run_id,created_at_utc,text,ai_model,match_model,parser_ms,match_ms,namer_ms,estimate_ms,total_ms,parser_error,parsed,resolved,saved,corrections,confirmed_at_utc,from_photo\r\n");
        // jsonb comes back reformatted, so the JSON columns are checked by content.
        runs.Should().Contain($"{runId},2026-11-22T09:00:00Z,\"two eggs, a banana\",meta/muse-ember,test/match,2398,310,120,,3000,,")
            .And.Contain("egg").And.Contain("\"GramsChanged, MatchChanged\",2026-11-22T09:01:00Z");
        runs.Split("\r\n", StringSplitOptions.RemoveEmptyEntries).Should().HaveCount(2, "a header and the account's own run");
        var chats = files["onboarding_chats.csv"];
        chats.Should().StartWith("updated_at_utc,model,turns,draft,messages,rejected,quick_replies\r\n")
            .And.Contain("2026-12-01T08:00:00Z,test/chat,3,").And.Contain("heightCm").And.Contain("Hello my own chat").And.Contain("Skip");
        chats.Split("\r\n", StringSplitOptions.RemoveEmptyEntries).Should().HaveCount(2, "a header and the account's own chat");
        string.Concat(files.Values).Should().NotContain("someone else's");
    }

    [Fact]
    public async Task Empty_templates_are_included_in_the_export()
    {
        await using var s = new UserScope(fixture, await fixture.CreateUserAsync());
        s.Db.Templates.Add(new WorkoutTemplate { UserId = s.UserId, Name = "Mobility", SortOrder = 0 });
        await s.Db.SaveChangesAsync();

        var files = Unzip(await new DataExport(s.Db).ZipAsync(default));

        files["templates.csv"].Should().StartWith("template,archived,exercise,exercise_order,superset_group,working_sets,rep_min,rep_max,rest_seconds\r\n")
            .And.Contain("Mobility,false,,,,,,,\r\n");
    }

    [Fact]
    public async Task Streamed_zip_matches_in_memory_csv_across_multiple_flush_boundaries()
    {
        await using var s = new UserScope(fixture, await fixture.CreateUserAsync());
        var start = new DateTimeOffset(2026, 1, 1, 8, 0, 0, TimeSpan.Zero);
        var bench = await s.Db.Exercises.FirstAsync(e => e.Name == "Bench press");

        // Bodyweight (> 32 KB: 1700 rows)
        var expectedBodyweight = new Csv("date", "weight_kg", "waist_cm");
        var startDay = new DateOnly(2021, 1, 1);
        var weights = new List<BodyweightEntry>(1700);
        for (var i = 0; i < 1700; i++)
        {
            var entry = new BodyweightEntry
            {
                UserId = s.UserId,
                Date = startDay.AddDays(i),
                WeightKg = 80m + (i % 50) * 0.1m,
                WaistCm = i % 2 == 0 ? 85.5m : null,
            };
            weights.Add(entry);
            expectedBodyweight.Row(entry.Date, entry.WeightKg, entry.WaistCm);
        }
        s.Db.Bodyweights.AddRange(weights);

        // Sets (> 32 KB: 650 rows across 13 sessions)
        var expectedSets = new Csv("workout_id", "exercise", "exercise_order", "superset_group", "set_number", "warmup", "weight_kg", "reps", "rpe", "completed_at_utc", "seconds", "reps_right", "effective_weight_kg");
        var sessions = new List<WorkoutSession>(13);
        for (var w = 0; w < 13; w++)
        {
            var sessionStart = start.AddDays(w);
            var session = new WorkoutSession
            {
                UserId = s.UserId,
                StartedAt = sessionStart,
                EndedAt = sessionStart.AddHours(1),
                Notes = $"Session {w}, \"heavy\"",
                Exercises =
                [
                    new SessionExercise
                    {
                        ExerciseId = bench.Id,
                        SortOrder = 0,
                        WorkingSets = 50,
                        RepMin = 6,
                        RepMax = 10,
                        RestSeconds = 120,
                        WeightIncrementKg = 2.5m,
                        Sets = Enumerable.Range(1, 50).Select(n => new SetEntry
                        {
                            ClientId = Guid.NewGuid(),
                            SetNumber = n,
                            IsWarmup = n == 1,
                            WeightKg = 60m + w * 2.5m,
                            Reps = 8,
                            Rpe = n % 3 == 0 ? 8.5m : null,
                            CompletedAt = sessionStart.AddMinutes(n),
                        }).ToList(),
                    },
                ],
            };
            sessions.Add(session);
        }
        s.Db.Sessions.AddRange(sessions);

        // Food log (> 48 KB: 350 rows with Cyrillic, commas, quotes and formula-like text)
        var expectedFoodLog = new Csv("date", "meal", "description", "status", "grams", "kcal", "protein_g", "carbs_g", "fat_g", "fiber_g", "saturated_fat_g", "source", "ai_model", "match_model", "created_at_utc", "unit", "parse_run_id", "parse_item_index");
        var foodEntries = new List<FoodLogEntry>(350);
        for (var i = 0; i < 350; i++)
        {
            var entry = new FoodLogEntry
            {
                UserId = s.UserId,
                Date = startDay.AddDays(i),
                Meal = (Meal)(i % 4),
                Description = i % 7 == 0 ? $"=Баница \"{i}\", 2 парчета" : $"Пилешко филе, ред {i}",
                Status = i % 2 == 0 ? "raw" : null,
                Grams = 150m + i % 100,
                Kcal = 300.5m,
                ProteinG = 35.2m,
                CarbsG = 12.1m,
                FatG = 8.4m,
                FiberG = i % 3 == 0 ? 2.5m : null,
                SaturatedFatG = i % 4 == 0 ? 1.5m : null,
                Source = EntrySource.Ai,
                AiModel = "test/parser",
                MatchModel = "test/matcher",
                CreatedAt = start.AddMinutes(i),
                Unit = i % 5 == 0 ? FoodUnit.Millilitres : FoodUnit.Grams,
            };
            foodEntries.Add(entry);
            expectedFoodLog.Row(entry.Date, entry.Meal.ToString(), entry.Description, entry.Status, entry.Grams, entry.Kcal, entry.ProteinG, entry.CarbsG, entry.FatG, entry.FiberG, entry.SaturatedFatG, entry.Source.ToString(), entry.AiModel, entry.MatchModel, entry.CreatedAt, entry.Unit == FoodUnit.Millilitres ? "ml" : "g", entry.ParseRunId, entry.ParseItemIndex);
        }
        s.Db.FoodLog.AddRange(foodEntries);

        // AI calls (> 32 KB: 550 rows)
        var expectedAiCalls = new Csv("at_utc", "task", "model", "input_tokens", "output_tokens", "cost_usd", "duration_ms", "failed");
        var aiCalls = new List<AiCall>(550);
        for (var i = 0; i < 550; i++)
        {
            var call = new AiCall
            {
                UserId = s.UserId,
                At = start.AddSeconds(i * 10),
                Task = "parser",
                Model = "meta/muse-ember",
                InputTokens = 400 + i,
                OutputTokens = 150 + i % 50,
                Cost = 0.00012345m,
                DurationMs = 1200 + i,
                Failed = i % 19 == 0,
            };
            aiCalls.Add(call);
            expectedAiCalls.Row(call.At, call.Task, call.Model, call.InputTokens, call.OutputTokens, call.Cost?.ToString("0.########", System.Globalization.CultureInfo.InvariantCulture), call.DurationMs, call.Failed);
        }
        s.Db.AiCalls.AddRange(aiCalls);

        // Parse runs (> 48 KB: 150 rows with JSONB columns)
        var runs = new List<ParseRun>(150);
        for (var i = 0; i < 150; i++)
        {
            runs.Add(new ParseRun
            {
                UserId = s.UserId,
                CreatedAt = start.AddMinutes(i * 2),
                Text = $"Meal description number {i}, with extra \"details\" and Cyrillic кисело мляко",
                AiModel = "meta/muse-ember",
                MatchModel = "test/match",
                ParserMs = 1500 + i,
                MatchMs = 200,
                NamerMs = 100,
                TotalMs = 1800 + i,
                Parsed = $$"""[{"name":"item {{i}}","grams":200,"notes":"long text for chunking {{new string('a', 120)}}"}]""",
                Resolved = $$"""[{"food":"Food {{i}}","confidence":"high"}]""",
                Saved = $$"""[{"grams":200}]""",
                Corrections = i % 2 == 0 ? ParseCorrection.None : ParseCorrection.GramsChanged,
                ConfirmedAt = start.AddMinutes(i * 2 + 1),
            });
        }
        s.Db.ParseRuns.AddRange(runs);
        await s.Db.SaveChangesAsync();

        foreach (var session in sessions)
        {
            foreach (var set in session.Exercises[0].Sets)
            {
                expectedSets.Row(session.Id, "Bench press", 0, null, set.SetNumber, set.IsWarmup, set.WeightKg, set.Reps, set.Rpe, set.CompletedAt, set.Seconds, null, set.WeightKg);
            }
        }

        // Reload ParseRuns as Postgres formats jsonb canonically.
        var expectedParseRuns = new Csv("parse_run_id", "created_at_utc", "text", "ai_model", "match_model", "parser_ms", "match_ms", "namer_ms", "estimate_ms",
            "total_ms", "parser_error", "parsed", "resolved", "saved", "corrections", "confirmed_at_utc", "from_photo");
        foreach (var r in await s.Db.ParseRuns.AsNoTracking().OrderBy(r => r.CreatedAt).ThenBy(r => r.Id).ToListAsync())
        {
            expectedParseRuns.Row(r.Id, r.CreatedAt, r.Text, r.AiModel, r.MatchModel, r.ParserMs, r.MatchMs, r.NamerMs, r.EstimateMs,
                r.TotalMs, r.ParserError, r.Parsed, r.Resolved, r.Saved, r.Corrections == ParseCorrection.None ? null : r.Corrections.ToString(), r.ConfirmedAt, r.FromPhoto);
        }

        var files = Unzip(await new DataExport(s.Db).ZipAsync(default));

        files.Should().HaveCount(25);
        files["bodyweight.csv"].Length.Should().BeGreaterThan(Csv.FlushThreshold * 2);
        files["sets.csv"].Length.Should().BeGreaterThan(Csv.FlushThreshold * 2);
        files["food_log.csv"].Length.Should().BeGreaterThan(Csv.FlushThreshold * 2);
        files["ai_calls.csv"].Length.Should().BeGreaterThan(Csv.FlushThreshold * 2);
        files["parse_runs.csv"].Length.Should().BeGreaterThan(Csv.FlushThreshold * 2);

        files["bodyweight.csv"].Should().Be(expectedBodyweight.ToString());
        files["sets.csv"].Should().Be(expectedSets.ToString());
        files["food_log.csv"].Should().Be(expectedFoodLog.ToString());
        files["ai_calls.csv"].Should().Be(expectedAiCalls.ToString());
        files["parse_runs.csv"].Should().Be(expectedParseRuns.ToString());
        files["onboarding_chats.csv"].Should().Be("updated_at_utc,model,turns,draft,messages,rejected,quick_replies\r\n");
    }

    [Fact]
    public async Task Every_user_owned_entity_is_exported_or_explicitly_excluded()
    {
        await using var s = new UserScope(fixture, await fixture.CreateUserAsync());
        var exportedFiles = Unzip(await new DataExport(s.Db).ZipAsync(default)).Keys.ToHashSet();

        var exportedByEntity = new Dictionary<Type, string>
        {
            [typeof(UserProfile)] = "profile.csv",
            [typeof(BodyweightEntry)] = "bodyweight.csv",
            [typeof(WorkoutSession)] = "workouts.csv",
            [typeof(WorkoutTemplate)] = "templates.csv",
            [typeof(Exercise)] = "custom_exercises.csv",
            [typeof(FoodDay)] = "food_days.csv",
            [typeof(FoodLogEntry)] = "food_log.csv",
            [typeof(FoodLogRequest)] = "food_requests.csv",
            [typeof(MaintenanceEstimate)] = "maintenance_estimates.csv",
            [typeof(NutritionTargetDay)] = "nutrition_targets.csv",
            [typeof(WeeklySummary)] = "weekly_summaries.csv",
            [typeof(Feedback)] = "feedback.csv",
            [typeof(LabelScan)] = "label_scans.csv",
            [typeof(FoodItem)] = "private_foods.csv",
            [typeof(SavedMeal)] = "saved_meals.csv",
            [typeof(UserExerciseSettings)] = "exercise_settings.csv",
            [typeof(UsualFood)] = "usual_foods.csv",
            [typeof(AiCall)] = "ai_calls.csv",
            [typeof(ParseRun)] = "parse_runs.csv",
            [typeof(OnboardingChat)] = "onboarding_chats.csv",
            [typeof(PushSubscription)] = "push_subscriptions.csv",
        };
        var excluded = new HashSet<Type>
        {
            typeof(AdminAudit),      // admin action log, not user-owned data (SPEC section 12)
            typeof(ErrorEvent),      // diagnostics, not user-filtered (SPEC section 11)
            typeof(PasswordReset),   // one-time reset token hashes (SPEC section 12)
        };

        var userOwnedTypes = s.Db.Model.GetEntityTypes()
            .Where(e => e.GetTableName() is not null
                        && e.ClrType.Namespace?.StartsWith("Plate.", StringComparison.Ordinal) == true
                        && e.GetProperties().Any(p => p.Name is "UserId" or "OwnerUserId"))
            .Select(e => e.ClrType)
            .ToHashSet();

        foreach (var type in userOwnedTypes)
        {
            if (excluded.Contains(type))
            {
                continue;
            }

            exportedByEntity.Should().ContainKey(type, "every user-owned entity must be exported in DataExport or explicitly excluded");
            exportedFiles.Should().Contain(exportedByEntity[type]);
        }
    }

    /// <summary>File name to text, after checking each file starts with the UTF-8 byte order mark.</summary>
    internal static Dictionary<string, string> Unzip(byte[] zipBytes)
    {
        using var zip = new ZipArchive(new MemoryStream(zipBytes));
        return zip.Entries.ToDictionary(e => e.Name, e =>
        {
            using var stream = new MemoryStream();
            e.Open().CopyTo(stream);
            var bytes = stream.ToArray();
            bytes.Take(3).Should().Equal(Encoding.UTF8.Preamble.ToArray());
            return Encoding.UTF8.GetString(bytes, 3, bytes.Length - 3);
        });
    }
}
