using System.Data.Common;
using FluentAssertions;
using Plate.Core.Domain;
using Plate.Web.Data;
using Plate.Web.Features.Food;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Npgsql;

namespace Plate.Web.Tests;

public class FoodSearchEquivalenceTests(PostgresFixture fixture) : IClassFixture<PostgresFixture>
{
    [Theory]
    [InlineData("oats")]
    [InlineData("пиле")]
    [InlineData("мляко")]
    [InlineData("бял ориз")]
    [InlineData("chickn")]
    [InlineData("cottage cheese")]
    [InlineData("banana, raw")]
    [InlineData("кисело мляко 2%")]
    [InlineData("pasta")]
    [InlineData("кашкавал")]
    [InlineData("rice cooked")]
    [InlineData("skyr")]
    public async Task Picker_and_matcher_results_equal_the_original_queries(string query)
    {
        await using var s = new UserScope(fixture, await fixture.CreateUserAsync());
        // Include own-first ranking, a foreign private food, duplicates and partial multiword names.
        var foreign = await fixture.CreateUserAsync();
        s.Db.FoodItems.AddRange(
            new FoodItem { Name = query + " family recipe", OwnerUserId = s.UserId, Source = FoodSource.Manual },
            new FoodItem { Name = query + " secret recipe", OwnerUserId = foreign, Source = FoodSource.Manual },
            new FoodItem { Name = "Plain " + query + ", cooked", NameBg = "Просто " + query, Source = FoodSource.Usda });
        await s.Db.SaveChangesAsync();
        foreach (var minScore in new[] { 0, 0.3, 0.5, 0.8, 1.0 })
        {
            var expected = await OriginalAsync(s, query, 120, minScore);
            var actual = await s.Foods.SearchAsync(query, 120, minScore, default);
            actual.Should().Equal(expected, "IDs, order, scores and nutrition must be unchanged at threshold {0}", minScore);
        }

        // The picker adds the plain food of an everyday word and shop products; the rest keeps its order.
        var plain = EverydayFoods.Find(query)?.Foods.Select(f => f.Name).ToHashSet() ?? [];
        Func<FoodMatch, bool> isPlain = f => plain.Contains(f.Name) || f.NameBg is not null && plain.Contains(f.NameBg);
        var original = await OriginalPickerAsync(s, query, 20);
        var picked = await s.Foods.SearchForPickerAsync(query, 20, default);
        picked.Where(f => !original.Contains(f) && !isPlain(f) && !FoodItemService.IsProduct(f)).Should().BeEmpty();
        picked.Where(f => original.Contains(f) && !isPlain(f)).Should().Equal(original.Where(f => picked.Contains(f) && !isPlain(f)));
        picked.Should().HaveCountGreaterThanOrEqualTo(original.Count);
    }

    [Fact]
    public async Task Exact_word_similarity_boundaries_are_included()
    {
        await using var s = new UserScope(fixture, await fixture.CreateUserAsync());
        var item = new FoodItem { Name = "two words", OwnerUserId = s.UserId, Source = FoodSource.Manual };
        s.Db.FoodItems.Add(item);
        await s.Db.SaveChangesAsync();
        var boundary = await s.Db.Database.SqlQuery<double>($"SELECT word_similarity('word', 'two words')::float8 AS \"Value\"").SingleAsync();
        (await s.Foods.SearchAsync("word", 120, boundary, default)).Should().Contain(x => x.Id == item.Id);
        (await s.Foods.SearchAsync("word", 120, Math.BitIncrement(boundary), default)).Should().NotContain(x => x.Id == item.Id);
    }

    [Fact]
    public async Task A_search_preserves_the_callers_transaction_and_similarity_setting()
    {
        await using var s = new UserScope(fixture, await fixture.CreateUserAsync());
        await using var transaction = await s.Db.Database.BeginTransactionAsync();
        await s.Db.Database.ExecuteSqlRawAsync("SET LOCAL pg_trgm.word_similarity_threshold = 0.9");
        var item = new FoodItem { Name = "Transaction banana", OwnerUserId = s.UserId, Source = FoodSource.Manual };
        s.Db.FoodItems.Add(item);
        await s.Db.SaveChangesAsync();
        (await s.Foods.SearchAsync("banana", 120, 0.3, default)).Should().Equal(await OriginalAsync(s, "banana", 120, 0.3));
        var setting = await s.Db.Database.SqlQuery<string>($"SELECT current_setting('pg_trgm.word_similarity_threshold') AS \"Value\"").SingleAsync();
        setting.Should().Be("0.9");
        (await s.Db.FoodItems.AnyAsync(x => x.Id == item.Id)).Should().BeTrue();
        await transaction.CommitAsync();
    }

    [Fact]
    public async Task A_search_batch_matches_standalone_results_and_restores_the_callers_setting()
    {
        await using var s = new UserScope(fixture, await fixture.CreateUserAsync());
        var expected50 = await s.Foods.SearchAsync("banana", 50, 0.5, default);
        var expected30 = await s.Foods.SearchAsync("banana", 50, 0.3, default);

        await using var transaction = await s.Db.Database.BeginTransactionAsync();
        await s.Db.Database.ExecuteSqlRawAsync("SET LOCAL pg_trgm.word_similarity_threshold = 0.9");
        var (a, b, c) = await s.Foods.RunInSearchScopeAsync(async () =>
        {
            var first = await s.Foods.SearchAsync("banana", 50, 0.5, default);
            var repeated = await s.Foods.SearchAsync("banana", 50, 0.5, default);
            var looser = await s.Foods.SearchAsync("banana", 50, 0.3, default);
            return (first, repeated, looser);
        }, default);

        a.Should().Equal(expected50);
        b.Should().Equal(expected50);
        c.Should().Equal(expected30);
        var setting = await s.Db.Database.SqlQuery<string>($"SELECT current_setting('pg_trgm.word_similarity_threshold') AS \"Value\"").SingleAsync();
        setting.Should().Be("0.9");
        await transaction.CommitAsync();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task The_actual_matcher_query_can_use_the_search_indexes(bool includeBrand)
    {
        var capture = new CaptureSearch();
        var user = await fixture.CreateUserAsync();
        await using var db = fixture.CreateContext(user, null, capture);
        // Finish index maintenance after the fixture's bulk seed before checking a normal planner choice.
        await db.Database.ExecuteSqlRawAsync("VACUUM (ANALYZE) \"FoodItems\"");
        var foods = new FoodItemService(db, new FixedCurrentUser(user), new FakeFoodDatabase());
        await foods.SearchAsync("chicken breast", 50, 0.3, default, includeBrand);
        capture.Sql.Should().NotBeNull();

        foreach (var generic in new[] { false, true })
        {
            var plan = await ExplainAsync(capture, generic);
            plan.Should().Contain("Bitmap Index Scan", "generic={0}", generic).And.Contain("IX_FoodItems_Name");
            if (includeBrand) plan.Should().Contain("IX_FoodItems_Brand", "generic={0}", generic);
            // The score has to stay a step of its own, or word_similarity runs twice for each row that matches.
            plan.Should().Contain("\"Alias\": \"score\"", "generic={0}", generic);
            plan.Should().NotContain("\"Node Type\": \"Seq Scan\"", "generic={0}", generic);
        }
    }

    [Fact]
    public async Task The_picker_query_uses_the_search_indexes_under_a_generic_plan()
    {
        var capture = new CaptureSearch();
        var user = await fixture.CreateUserAsync();
        await using var db = fixture.CreateContext(user, null, capture);
        await db.Database.ExecuteSqlRawAsync("VACUUM (ANALYZE) \"FoodItems\"");
        var foods = new FoodItemService(db, new FixedCurrentUser(user), new FakeFoodDatabase());
        await foods.SearchForPickerAsync("chicken breast", 20, default);
        capture.Sql.Should().NotBeNull();

        foreach (var generic in new[] { false, true })
        {
            var plan = await ExplainAsync(capture, generic);
            plan.Should().Contain("Bitmap Index Scan", "generic={0}", generic).And.Contain("IX_FoodItems_Name");
            plan.Should().NotContain("\"Node Type\": \"Seq Scan\"", "generic={0}", generic);
        }
    }

    private async Task<string> ExplainAsync(CaptureSearch capture, bool generic)
    {
        await using var connection = new NpgsqlConnection(fixture.ConnectionString);
        await connection.OpenAsync();
        await using var transaction = await connection.BeginTransactionAsync();
        foreach (var (setupSql, parameters) in capture.SetupCommands)
        {
            await using var setup = new NpgsqlCommand(setupSql, connection, transaction);
            setup.Parameters.AddRange(parameters.Select(p => new NpgsqlParameter(p.ParameterName, p.Value ?? DBNull.Value)).ToArray());
            await setup.ExecuteNonQueryAsync();
        }

        if (!generic)
        {
            await using var custom = new NpgsqlCommand("EXPLAIN (FORMAT JSON) " + capture.Sql, connection, transaction);
            custom.Parameters.AddRange(capture.Parameters.Select(p => new NpgsqlParameter(p.ParameterName, p.Value ?? DBNull.Value)).ToArray());
            return (string)(await custom.ExecuteScalarAsync())!;
        }

        var sql = capture.Sql!;
        var types = new List<string>(capture.Parameters.Count);
        var args = new List<string>(capture.Parameters.Count);
        for (var i = 0; i < capture.Parameters.Count; i++)
        {
            var p = capture.Parameters[i];
            var (pgType, literal) = p.Value switch
            {
                string s => ("text", $"'{s.Replace("'", "''")}'"),
                bool b => ("boolean", b ? "true" : "false"),
                int n => ("integer", n.ToString(System.Globalization.CultureInfo.InvariantCulture)),
                double d => ("float8", d.ToString("R", System.Globalization.CultureInfo.InvariantCulture)),
                string[] arr => ("text[]", $"ARRAY[{string.Join(',', arr.Select(s => $"'{s.Replace("'", "''")}'"))}]::text[]"),
                _ => throw new InvalidOperationException($"Unexpected parameter type {p.Value?.GetType()}"),
            };
            types.Add(pgType);
            args.Add(literal);
        }

        for (var i = capture.Parameters.Count - 1; i >= 0; i--)
        {
            var name = capture.Parameters[i].ParameterName.TrimStart('@');
            sql = System.Text.RegularExpressions.Regex.Replace(sql, $@"@{System.Text.RegularExpressions.Regex.Escape(name)}\b", $"${i + 1}");
        }

        await using (var prepare = new NpgsqlCommand($"PREPARE explain_generic ({string.Join(", ", types)}) AS {sql}", connection, transaction))
            await prepare.ExecuteNonQueryAsync();
        await using (var mode = new NpgsqlCommand("SET LOCAL plan_cache_mode = force_generic_plan", connection, transaction))
            await mode.ExecuteNonQueryAsync();
        try
        {
            await using var execute = new NpgsqlCommand($"EXPLAIN (FORMAT JSON) EXECUTE explain_generic ({string.Join(", ", args)})", connection, transaction);
            return (string)(await execute.ExecuteScalarAsync())!;
        }
        finally
        {
            await using var deallocate = new NpgsqlCommand("DEALLOCATE explain_generic", connection, transaction);
            await deallocate.ExecuteNonQueryAsync();
        }
    }

    private sealed class CaptureSearch : DbCommandInterceptor
    {
        public string? Sql;
        public List<NpgsqlParameter> Parameters = [];
        public List<(string Sql, List<NpgsqlParameter> Parameters)> SetupCommands = [];

        public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(DbCommand command, CommandEventData eventData,
            InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            if (command.CommandText.Contains("set_config("))
            {
                SetupCommands.Add((command.CommandText, CopyParams(command)));
            }
            return ValueTask.FromResult(result);
        }

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command, CommandEventData eventData,
            InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        {
            if (command.CommandText.Contains("word_similarity("))
            {
                Sql = command.CommandText;
                Parameters = CopyParams(command);
            }
            return ValueTask.FromResult(result);
        }

        private static List<NpgsqlParameter> CopyParams(DbCommand command) =>
            command.Parameters.Cast<NpgsqlParameter>().Select(p => new NpgsqlParameter(p.ParameterName, p.Value ?? DBNull.Value)).ToList();
    }

    // Pin both pre-optimization SQL shapes as an independent equivalence oracle; the matcher's reads a product by its package name.
    private static Task<List<FoodMatch>> OriginalAsync(UserScope s, string q, int take, double minScore) =>
        s.Db.Database.SqlQuery<FoodMatch>($"""
            SELECT f."Id", CASE WHEN f."Source" = 'OpenFoodFacts' THEN COALESCE(f."NameBg", f."Name") ELSE f."Name" END AS "Name", f."NameBg", f."Brand", f."KcalPer100g", f."ProteinPer100g", f."CarbsPer100g", f."FatPer100g",
                   f."FiberPer100g", f."SaturatedFatPer100g", f."DefaultServingGrams", f."OwnerUserId" IS NOT NULL AS "Own",
                   (f."Source" = 'Manual' AND f."OwnerUserId" IS NULL AND f."AddedByUserId" IS NOT NULL AND f."AddedByUserId" <> {s.UserId}) AS "ByOther",
                   GREATEST(word_similarity({q}, CASE WHEN f."Source" = 'OpenFoodFacts' THEN COALESCE(f."NameBg", f."Name") ELSE f."Name" END), word_similarity({q}, COALESCE(f."NameBg", '')))::float8 AS "Score",
                   f."PieceGrams", f."PackGrams", f."ValuesEstimated", f."Unit" = 'Millilitres' AS "PerMillilitre", f."Source", f."Category",
                   CASE WHEN f."Source" = 'OpenFoodFacts' AND f."NameBg" <> f."Name" THEN f."Name" END AS "Translation"
            FROM "FoodItems" f
            WHERE (f."OwnerUserId" IS NULL OR f."OwnerUserId" = {s.UserId})
              AND GREATEST(word_similarity({q}, CASE WHEN f."Source" = 'OpenFoodFacts' THEN COALESCE(f."NameBg", f."Name") ELSE f."Name" END), word_similarity({q}, COALESCE(f."NameBg", ''))) >= {minScore}
            ORDER BY "Own" DESC, "Score" DESC, length(CASE WHEN f."Source" = 'OpenFoodFacts' THEN COALESCE(f."NameBg", f."Name") ELSE f."Name" END), f."Id"
            LIMIT {take}
            """).ToListAsync();

    private static async Task<List<FoodMatch>> OriginalPickerAsync(UserScope s, string q, int take)
    {
        var lower = q.ToLowerInvariant();
        var heads = FoodItemService.HeadForms(q);
        var firsts = q.Trim().Contains(' ') ? [] : heads;
        var found = await s.Db.Database.SqlQuery<FoodMatch>($"""
            WITH m AS (
                SELECT f."Id", f."Name", f."NameBg", f."Brand", f."KcalPer100g", f."ProteinPer100g", f."CarbsPer100g", f."FatPer100g",
                       f."FiberPer100g", f."SaturatedFatPer100g", f."DefaultServingGrams", f."OwnerUserId" IS NOT NULL AS "Own",
                       (f."Source" = 'Manual' AND f."OwnerUserId" IS NULL AND f."AddedByUserId" IS NOT NULL AND f."AddedByUserId" <> {s.UserId}) AS "ByOther",
                       f."PieceGrams", f."PackGrams", f."ValuesEstimated", f."Unit" = 'Millilitres' AS "PerMillilitre", f."Source", f."Category",
                       GREATEST(word_similarity({q}, f."Name"), word_similarity({q}, COALESCE(f."NameBg", ''))) AS sim,
                       starts_with(lower(f."Name"), {lower}) OR starts_with(lower(COALESCE(f."NameBg", '')), {lower}) AS pre,
                       starts_with(lower(COALESCE(f."NameBg", '')), {lower}) AND NOT starts_with(lower(f."Name"), {lower}) AS pre_bg,
                       lower(btrim(split_part(f."Name", ',', 1))) = ANY({heads}) OR lower(btrim(split_part(COALESCE(f."NameBg", ''), ',', 1))) = ANY({heads}) AS head,
                       lower(split_part(btrim(regexp_replace(f."Name", '[,(/]', ' ', 'g')), ' ', 1)) = ANY({firsts})
                           OR lower(split_part(btrim(regexp_replace(COALESCE(f."NameBg", ''), '[,(/]', ' ', 'g')), ' ', 1)) = ANY({firsts}) AS first
                FROM "FoodItems" f
                WHERE (f."OwnerUserId" IS NULL OR f."OwnerUserId" = {s.UserId})
                  AND GREATEST(word_similarity({q}, f."Name"), word_similarity({q}, COALESCE(f."NameBg", ''))) >= 0.3
            )
            SELECT "Id", "Name", "NameBg", "Brand", "KcalPer100g", "ProteinPer100g", "CarbsPer100g", "FatPer100g",
                   "FiberPer100g", "SaturatedFatPer100g", "DefaultServingGrams", "Own", "ByOther", (sim + CASE WHEN pre THEN 1 ELSE 0 END)::float8 AS "Score",
                   "PieceGrams", "PackGrams", "ValuesEstimated", "PerMillilitre", "Source", "Category", NULL::text AS "Translation"
            FROM m
            ORDER BY "Own" DESC, head DESC, head AND ("Source" = 'OpenFoodFacts' OR ("Source" = 'Reference' AND COALESCE("Brand", '') <> '')), first DESC, pre DESC, CASE WHEN pre_bg THEN length("NameBg") WHEN pre THEN length("Name") END, sim DESC, length("Name"), "Id"
            LIMIT {take * 2}
            """).ToListAsync();
        var keep = found.GroupBy(f => (f.Own, Name: f.Name.ToLowerInvariant(), Brand: f.Brand?.ToLowerInvariant()))
            .Select(g => g.MinBy(f => f.Id)!.Id).ToHashSet();
        return found.Where(f => keep.Contains(f.Id)).Take(take).ToList();
    }
}
