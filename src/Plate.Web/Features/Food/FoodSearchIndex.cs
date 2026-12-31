using System.Buffers;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Plate.Web.Data;

namespace Plate.Web.Features.Food;

/// <summary>pg_trgm's trigrams and word_similarity (contrib/pg_trgm/trgm_op.c, PostgreSQL 18), for text in memory.</summary>
internal static class Trigrams
{
    private static readonly uint[] Table = MakeTable();

    private static uint[] MakeTable()
    {
        var t = new uint[256];
        for (uint n = 0; n < 256; n++)
        {
            var c = n;
            for (var k = 0; k < 8; k++) c = (c & 1) != 0 ? 0xEDB88320 ^ (c >> 1) : c >> 1;
            t[n] = c;
        }

        return t;
    }

    public static void Append(List<int> into, string? text)
    {
        if (string.IsNullOrEmpty(text)) return;
        Span<char> window = stackalloc char[3];
        var i = 0;
        while (i < text.Length)
        {
            while (i < text.Length && !char.IsLetterOrDigit(text[i])) i++;
            if (i >= text.Length) return;
            window[0] = window[1] = ' ';
            while (i < text.Length && char.IsLetterOrDigit(text[i]))
            {
                window[2] = char.ToLowerInvariant(text[i++]);
                into.Add(Compact(window));
                window[0] = window[1];
                window[1] = window[2];
            }

            window[2] = ' ';
            into.Add(Compact(window));
        }
    }

    private static int Compact(ReadOnlySpan<char> w)
    {
        if (w[0] < 128 && w[1] < 128 && w[2] < 128) return w[0] | w[1] << 8 | w[2] << 16;
        Span<byte> bytes = stackalloc byte[9];
        var n = Encoding.UTF8.GetBytes(w, bytes);
        var crc = 0xFFFFFFFFu;
        for (var i = 0; i < n; i++) crc = Table[((crc >> 24) ^ bytes[i]) & 0xFF] ^ (crc << 8);
        return (int)((crc ^ 0xFFFFFFFF) & 0xFFFFFF);
    }

    /// <summary>iterate_word_similarity: <paramref name="last"/> is all -1 on entry and exit, one slot per distinct trigram.</summary>
    public static float WordSimilarity(ReadOnlySpan<int> name, bool[] found, int unique, int[] last)
    {
        if (unique == 0 || name.Length == 0) return 0;
        int ulen2 = 0, count = 0, lower = -1;
        float max = 0;
        for (var i = 0; i < name.Length; i++)
        {
            var t = name[i];
            var isFound = found[t];
            if (lower < 0 && !isFound) continue;
            if (last[t] < 0)
            {
                ulen2++;
                if (isFound) count++;
            }

            last[t] = i;
            if (!isFound) continue;
            if (lower == -1)
            {
                lower = i;
                ulen2 = 1;
            }

            var cur = count / (float)(unique + ulen2 - count);
            int tmpCount = count, tmpLen = ulen2, prev = lower;
            for (var k = lower; k <= i; k++)
            {
                var sim = tmpCount / (float)(unique + tmpLen - tmpCount);
                if (sim > cur)
                {
                    cur = sim;
                    ulen2 = tmpLen;
                    lower = k;
                    count = tmpCount;
                }

                if (last[name[k]] == k)
                {
                    tmpLen--;
                    if (found[name[k]]) tmpCount--;
                }
            }

            if (cur > max) max = cur;
            for (var k = prev; k < lower; k++)
            {
                if (last[name[k]] == k) last[name[k]] = -1;
            }
        }

        foreach (var t in name) last[t] = -1;
        return max;
    }
}

public class FoodIndexRow
{
    public int Id { get; set; }
    public string? OwnerUserId { get; set; }
    public string? AddedByUserId { get; set; }
    public string Name { get; set; } = "";
    public string? NameBg { get; set; }
    public string? Brand { get; set; }
    public decimal KcalPer100g { get; set; }
    public decimal ProteinPer100g { get; set; }
    public decimal CarbsPer100g { get; set; }
    public decimal FatPer100g { get; set; }
    public decimal? FiberPer100g { get; set; }
    public decimal? SaturatedFatPer100g { get; set; }
    public decimal? DefaultServingGrams { get; set; }
    public decimal? PieceGrams { get; set; }
    public decimal? PackGrams { get; set; }
    public bool ValuesEstimated { get; set; }
    public bool PerMillilitre { get; set; }
    public string Source { get; set; } = "";
    public string? Category { get; set; }

    /// <summary>A product with a Bulgarian name goes by it in the matcher (<see cref="FoodItemService.SearchAsync"/>).</summary>
    public bool ByPackageName => Source == "OpenFoodFacts" && NameBg is not null;
}

/// <summary>One version of every food's names and trigrams.</summary>
public sealed class FoodCatalogue
{
    private readonly FoodIndexRow[] rows;
    private readonly Dictionary<int, int> ids = [];
    // Every text's trigrams one after another: text 2n is row n's Name, 2n+1 its NameBg.
    private readonly int[] trigrams;
    private readonly int[] starts;
    // For each trigram, the texts that have it.
    private readonly int[] postings;
    private readonly int[] postingStarts;
    private readonly Dictionary<string, int[]> brands = new(StringComparer.Ordinal);
    public long Version { get; }
    public int DistinctTrigrams => ids.Count;

    public FoodCatalogue(FoodIndexRow[] rows, long version)
    {
        this.rows = rows;
        Version = version;
        var all = new List<int>(rows.Length * 90);
        starts = new int[rows.Length * 2 + 1];
        var work = new List<int>(256);
        for (var n = 0; n < rows.Length; n++)
        {
            Add(rows[n].Name, n * 2);
            Add(rows[n].NameBg, n * 2 + 1);
            if (rows[n].Brand is { } brand && !brands.ContainsKey(brand))
            {
                work.Clear();
                Trigrams.Append(work, brand);
                var mapped = new int[work.Count];
                for (var i = 0; i < work.Count; i++) mapped[i] = IdOf(work[i]);
                brands[brand] = mapped;
            }
        }

        trigrams = [.. all];
        starts[^1] = trigrams.Length;
        var sizes = new int[ids.Count + 1];
        var lastText = new int[ids.Count];
        Array.Fill(lastText, -1);
        for (var t = 0; t < rows.Length * 2; t++)
            foreach (var g in Text(t))
                if (lastText[g] != t) { lastText[g] = t; sizes[g + 1]++; }
        for (var g = 0; g < ids.Count; g++) sizes[g + 1] += sizes[g];
        postingStarts = (int[])sizes.Clone();
        postings = new int[sizes[^1]];
        Array.Fill(lastText, -1);
        for (var t = 0; t < rows.Length * 2; t++)
            foreach (var g in Text(t))
                if (lastText[g] != t) { lastText[g] = t; postings[sizes[g]++] = t; }

        void Add(string? text, int slot)
        {
            starts[slot] = all.Count;
            work.Clear();
            Trigrams.Append(work, text);
            foreach (var g in work) all.Add(IdOf(g));
        }
    }

    private int IdOf(int trigram)
    {
        ref var id = ref CollectionsMarshal.GetValueRefOrAddDefault(ids, trigram, out var known);
        if (!known) id = ids.Count - 1;
        return id;
    }

    /// <summary>The text the matcher reads as row n's name.</summary>
    private int MainText(int n) => rows[n].ByPackageName ? n * 2 + 1 : n * 2;

    private ReadOnlySpan<int> Text(int t) => trigrams.AsSpan(starts[t], starts[t + 1] - starts[t]);

    public long Bytes => trigrams.Length * 4L + starts.Length * 4L + postings.Length * 4L + postingStarts.Length * 4L;

    /// <summary>A query's trigrams against this catalogue; those no name has still count in the similarity.</summary>
    private readonly struct PreparedQuery(bool[] found, int[] last, int unique, int[] known) : IDisposable
    {
        public bool[] Found { get; } = found;
        public int[] Last { get; } = last;
        public int Unique { get; } = unique;
        public int[] Known { get; } = known;

        public void Dispose()
        {
            if (Found.Length > 0) ArrayPool<bool>.Shared.Return(Found);
            if (Last.Length > 0) ArrayPool<int>.Shared.Return(Last);
        }
    }

    private PreparedQuery Prepare(string q)
    {
        var raw = new List<int>();
        Trigrams.Append(raw, q);
        if (raw.Count == 0) return new PreparedQuery([], [], 0, []);

        var all = raw.ToHashSet();
        var found = ids.Count == 0 ? [] : ArrayPool<bool>.Shared.Rent(ids.Count);
        var last = ids.Count == 0 ? [] : ArrayPool<int>.Shared.Rent(ids.Count);
        if (ids.Count > 0)
        {
            Array.Clear(found, 0, ids.Count);
            Array.Fill(last, -1, 0, ids.Count);
        }

        var known = new List<int>(all.Count);
        foreach (var g in all)
        {
            if (ids.TryGetValue(g, out var id))
            {
                found[id] = true;
                known.Add(id);
            }
        }

        return new PreparedQuery(found, last, all.Count, [.. known]);
    }

    /// <summary>Row index and score of every food whose name reaches the threshold in one of the languages.</summary>
    private List<(int Row, float Score)> Candidates(in PreparedQuery q, double minScore, float pgThreshold, bool[]? alsoRows, Func<int, float, float>? extra, bool byPackageName = false)
    {
        var result = new List<(int, float)>();
        if (q.Unique == 0 || rows.Length == 0) return result;
        var textCount = rows.Length * 2;
        var counts = ArrayPool<int>.Shared.Rent(textCount);
        try
        {
            Array.Clear(counts, 0, textCount);
            foreach (var g in q.Known)
                foreach (var t in postings.AsSpan(postingStarts[g], postingStarts[g + 1] - postingStarts[g]))
                    counts[t]++;

            for (var n = 0; n < rows.Length; n++)
            {
                float score = 0;
                var main = byPackageName ? MainText(n) : n * 2;
                // The similarity can't be higher than the share of the query's trigrams the name has.
                if (extra is null)
                {
                    if ((double)(counts[main] / (float)q.Unique) >= minScore) score = Trigrams.WordSimilarity(Text(main), q.Found, q.Unique, q.Last);
                    if ((double)(counts[n * 2 + 1] / (float)q.Unique) >= minScore) score = Math.Max(score, Trigrams.WordSimilarity(Text(n * 2 + 1), q.Found, q.Unique, q.Last));
                }
                else
                {
                    if (counts[main] / (float)q.Unique >= pgThreshold) score = Trigrams.WordSimilarity(Text(main), q.Found, q.Unique, q.Last);
                    if (counts[n * 2 + 1] / (float)q.Unique >= pgThreshold) score = Math.Max(score, Trigrams.WordSimilarity(Text(n * 2 + 1), q.Found, q.Unique, q.Last));
                    if (score >= pgThreshold || (alsoRows is not null && alsoRows[n])) score = extra(n, score);
                }

                if ((double)score >= minScore) result.Add((n, score));
            }
        }
        finally
        {
            ArrayPool<int>.Shared.Return(counts);
        }

        return result;
    }

    private static bool Visible(FoodIndexRow r, string userId) => r.OwnerUserId is null || r.OwnerUserId == userId;

    private static FoodMatch Match(FoodIndexRow r, string userId, double score) => new(r.Id, r.Name, r.NameBg, r.Brand, r.KcalPer100g, r.ProteinPer100g, r.CarbsPer100g,
        r.FatPer100g, r.FiberPer100g, r.SaturatedFatPer100g, r.DefaultServingGrams, r.OwnerUserId is not null,
        r.Source == "Manual" && r.OwnerUserId is null && r.AddedByUserId is not null && r.AddedByUserId != userId,
        score, r.PieceGrams, r.PackGrams, r.ValuesEstimated, r.PerMillilitre, r.Source, r.Category);

    public List<FoodMatch> Search(string q, int take, double minScore, string[] brandTokens, string userId)
    {
        using var query = Prepare(q);
        var pgThreshold = MathF.Max(0, MathF.BitDecrement((float)minScore));
        List<(int Row, float Score)> found;
        if (brandTokens.Length == 0 || query.Unique == 0)
        {
            found = Candidates(in query, minScore, pgThreshold, null, null, byPackageName: true);
        }
        else
        {
            // Brands the query names in full (word_similarity(Brand, q) = 1) that also meet one of its words.
            var named = new HashSet<string>(StringComparer.Ordinal);
            foreach (var (brand, trigs) in brands)
            {
                if (trigs.Length > 0 && AllFound(trigs, query.Found) && Named(brand, q)) named.Add(brand);
            }

            if (named.Count == 0)
            {
                found = Candidates(in query, minScore, pgThreshold, null, null, byPackageName: true);
            }
            else
            {
                var reached = new HashSet<string>(StringComparer.Ordinal);
                foreach (var token in brandTokens)
                {
                    using var t = Prepare(token);
                    if (t.Unique == 0) continue;
                    foreach (var brand in named)
                    {
                        if (!reached.Contains(brand) && Trigrams.WordSimilarity(brands[brand], t.Found, t.Unique, t.Last) >= pgThreshold)
                            reached.Add(brand);
                    }
                }

                bool[]? also = null;
                if (reached.Count > 0 && rows.Length > 0)
                {
                    also = ArrayPool<bool>.Shared.Rent(rows.Length);
                    for (var n = 0; n < rows.Length; n++) also[n] = rows[n].Brand is { } b && reached.Contains(b);
                }

                var buffer = ArrayPool<int>.Shared.Rent(1024);
                try
                {
                    var foundFlags = query.Found;
                    var uniqueCount = query.Unique;
                    var lastSeen = query.Last;
                    found = Candidates(in query, minScore, pgThreshold, also, (n, score) =>
                    {
                        if (rows[n].Brand is not { } brand || !named.Contains(brand)) return score;
                        var b = brands[brand];
                        var name = Text(MainText(n));
                        score = Math.Max(score, Math.Max(Joined(b, name), Joined(name, b)));
                        if (rows[n].NameBg is null) return score;
                        var bg = Text(n * 2 + 1);
                        return Math.Max(score, Math.Max(Joined(b, bg), Joined(bg, b)));
                    }, byPackageName: true);

                    float Joined(ReadOnlySpan<int> a, ReadOnlySpan<int> b)
                    {
                        var len = a.Length + b.Length;
                        if (len > buffer.Length)
                        {
                            ArrayPool<int>.Shared.Return(buffer);
                            buffer = ArrayPool<int>.Shared.Rent(len);
                        }

                        a.CopyTo(buffer);
                        b.CopyTo(buffer.AsSpan(a.Length));
                        return Trigrams.WordSimilarity(buffer.AsSpan(0, len), foundFlags, uniqueCount, lastSeen);
                    }
                }
                finally
                {
                    ArrayPool<int>.Shared.Return(buffer);
                    if (also is not null) ArrayPool<bool>.Shared.Return(also);
                }
            }
        }

        return found.Where(f => Visible(rows[f.Row], userId))
            .OrderByDescending(f => rows[f.Row].OwnerUserId is not null).ThenByDescending(f => f.Score).ThenBy(f => MainName(rows[f.Row]).Length).ThenBy(f => rows[f.Row].Id)
            .Take(take).Select(f => Match(rows[f.Row], userId, f.Score) with { Name = MainName(rows[f.Row]), Translation = Translation(rows[f.Row]) }).ToList();

        static string MainName(FoodIndexRow r) => r.ByPackageName ? r.NameBg! : r.Name;

        static string? Translation(FoodIndexRow r) => r.ByPackageName && r.Name != r.NameBg ? r.Name : null;

        static bool AllFound(int[] trigs, bool[] foundFlags)
        {
            foreach (var g in trigs)
                if (!foundFlags[g]) return false;
            return true;
        }
    }

    /// <summary>word_similarity(brand, q) = 1: a run of the query's trigrams is exactly the brand's.</summary>
    private static bool Named(string brand, string q)
    {
        var b = new List<int>();
        var text = new List<int>();
        Trigrams.Append(b, brand);
        Trigrams.Append(text, q);
        if (b.Count == 0 || text.Count == 0) return false;
        var local = new Dictionary<int, int>(b.Count + text.Count);
        foreach (var g in b) local.TryAdd(g, local.Count);
        foreach (var g in text) local.TryAdd(g, local.Count);
        var found = new bool[local.Count];
        var last = new int[local.Count];
        Array.Fill(last, -1);
        var unique = 0;
        foreach (var g in b)
        {
            var id = local[g];
            if (!found[id]) { found[id] = true; unique++; }
        }

        var mapped = new int[text.Count];
        for (var i = 0; i < text.Count; i++) mapped[i] = local[text[i]];
        return Trigrams.WordSimilarity(mapped, found, unique, last) == 1f;
    }

    private static readonly SearchValues<char> Breaks = SearchValues.Create(",(/ ");

    public List<FoodMatch> Pick(string q, int take, bool excludeRecipes, string category, string[] heads, string[] firsts, string userId, bool productsOnly = false)
    {
        const StringComparison Same = StringComparison.OrdinalIgnoreCase;
        var found = new List<(int Row, float Sim, bool Own, bool Head, bool First, bool Pre, int PreLength, int Length)>();
        using var query = Prepare(q);
        foreach (var (n, sim) in Candidates(in query, 0.3, MathF.BitDecrement(0.3f), null, null))
        {
            var r = rows[n];
            if (!Visible(r, userId) || excludeRecipes && r.Source == "Recipe" || productsOnly && !FoodItemService.IsProduct(r.Source, r.Brand) || category.Length > 0 && r.Category != category) continue;
            var bg = r.NameBg ?? "";
            bool pre = r.Name.StartsWith(q, Same), preBg = !pre && bg.StartsWith(q, Same);
            found.Add((n, sim, r.OwnerUserId is not null, IsOne(Head(r.Name), heads) || IsOne(Head(bg), heads),
                firsts.Length > 0 && (IsOne(First(r.Name), firsts) || IsOne(First(bg), firsts)), pre || preBg,
                preBg ? bg.Length : pre ? r.Name.Length : int.MaxValue, r.Name.Length));
        }

        return found.OrderByDescending(f => f.Own).ThenByDescending(f => f.Head).ThenBy(f => f.Head && FoodItemService.IsProduct(rows[f.Row].Source, rows[f.Row].Brand)).ThenByDescending(f => f.First).ThenByDescending(f => f.Pre)
            .ThenBy(f => f.PreLength).ThenByDescending(f => f.Sim).ThenBy(f => f.Length).ThenBy(f => rows[f.Row].Id)
            .Take(take).Select(f => Match(rows[f.Row], userId, f.Sim + (f.Pre ? 1.0 : 0.0))).ToList();

        static ReadOnlySpan<char> Head(string s)
        {
            var comma = s.IndexOf(',');
            return (comma < 0 ? s : s.AsSpan(0, comma)).Trim(' ');
        }

        static ReadOnlySpan<char> First(string s)
        {
            var i = 0;
            while (i < s.Length && Breaks.Contains(s[i])) i++;
            var end = s.AsSpan(i).IndexOfAny(Breaks);
            return end < 0 ? s.AsSpan(i) : s.AsSpan(i, end);
        }

        static bool IsOne(ReadOnlySpan<char> word, string[] forms)
        {
            foreach (var form in forms)
                if (word.Equals(form, Same)) return true;
            return false;
        }
    }

    public List<FoodMatch> SharedByName(string[] usda, string[] reference)
    {
        var (u, r) = (usda.ToHashSet(StringComparer.Ordinal), reference.ToHashSet(StringComparer.Ordinal));
        return rows.Where(f => f.OwnerUserId is null && (f.Source == "Usda" && u.Contains(f.Name) || f.Source == "Reference" && f.NameBg is not null && r.Contains(f.NameBg)))
            .Select(f => Match(f, "", 1) with { ByOther = false }).ToList();
    }
}

/// <summary>The current <see cref="FoodCatalogue"/>, read again when a food was added, changed or deleted by any process.</summary>
public sealed class FoodSearchIndex(ILogger<FoodSearchIndex> log)
{
    private readonly SemaphoreSlim loading = new(1, 1);
    private volatile FoodCatalogue? current;

    public async Task<FoodCatalogue> CurrentAsync(AppDbContext db, CancellationToken ct)
    {
        var version = await VersionAsync(db, ct);
        if (current is { } ready && ready.Version == version) return ready;
        await loading.WaitAsync(ct);
        try
        {
            version = await VersionAsync(db, ct);
            if (current is { } other && other.Version == version) return other;
            var clock = Stopwatch.StartNew();
            var rows = await db.Database.SqlQuery<FoodIndexRow>($"""
                SELECT "Id", "OwnerUserId", "AddedByUserId", "Name", "NameBg", "Brand", "KcalPer100g", "ProteinPer100g", "CarbsPer100g", "FatPer100g",
                       "FiberPer100g", "SaturatedFatPer100g", "DefaultServingGrams", "PieceGrams", "PackGrams", "ValuesEstimated",
                       "Unit" = 'Millilitres' AS "PerMillilitre", "Source", "Category"
                FROM "FoodItems" ORDER BY "Id"
                """).ToArrayAsync(ct);
            var pool = new HashSet<string>(StringComparer.Ordinal);
            foreach (var r in rows)
            {
                r.Source = Reuse(r.Source);
                if (r.Category is { } c) r.Category = Reuse(c);
                if (r.Brand is { } b) r.Brand = Reuse(b);
                if (r.OwnerUserId is { } o) r.OwnerUserId = Reuse(o);
                if (r.AddedByUserId is { } a) r.AddedByUserId = Reuse(a);
            }

            var read = clock.ElapsedMilliseconds;
            current = new FoodCatalogue(rows, version);
            log.LogInformation("Food index: {Count} foods, {Trigrams} trigrams, read {Read} ms, built {Built} ms, arrays {Kb} KB",
                rows.Length, current.DistinctTrigrams, read, clock.ElapsedMilliseconds - read, current.Bytes / 1024);
            return current;

            string Reuse(string s)
            {
                if (pool.TryGetValue(s, out var existing)) return existing;
                pool.Add(s);
                return s;
            }
        }
        finally
        {
            loading.Release();
        }
    }

    private static Task<long> VersionAsync(AppDbContext db, CancellationToken ct) =>
        db.Database.SqlQuery<long>($"SELECT \"Version\" AS \"Value\" FROM \"FoodItemsVersion\"").SingleAsync(ct);
}
