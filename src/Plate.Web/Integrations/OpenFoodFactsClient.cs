using System.Diagnostics;
using System.Net;
using System.Text.Json.Nodes;
using Plate.Core.Nutrition;

namespace Plate.Web.Integrations;

/// <summary>
/// Open Food Facts lookups (SPEC 6.2): product by barcode through API v3, and text search. The API allows
/// 15 product reads and 10 searches per minute per IP, shared by all users, so callers cache every hit and
/// only search when the user asks.
/// </summary>
public class OpenFoodFactsClient(HttpClient http, ILogger<OpenFoodFactsClient> log) : IFoodDatabase
{
    private const string Fields = "code,product_name,product_name_en,product_name_bg,generic_name,generic_name_en,generic_name_bg,brands,quantity,nutriments,serving_quantity,serving_size,product_quantity,product_quantity_unit,categories_tags";

    public async Task<ProductLookup> GetByBarcodeAsync(string barcode, CancellationToken ct)
    {
        var (status, json) = await GetAsync("product", $"api/v3/product/{Uri.EscapeDataString(barcode)}?fields={Fields}", ct);
        if (status != LookupStatus.Found)
        {
            return ProductLookup.Of(status);
        }

        var product = json?["product"];
        if (product is null || json?["status"]?.GetValue<string>() == "failure")
        {
            return ProductLookup.Of(LookupStatus.NotFound);
        }

        var info = ReadProduct(product, barcode);
        return info is null ? ProductLookup.Of(LookupStatus.NoNutrition) : new ProductLookup(LookupStatus.Found, info);
    }

    public async Task<ProductSearch> SearchAsync(string query, CancellationToken ct)
    {
        var url = $"cgi/search.pl?search_terms={Uri.EscapeDataString(query)}&search_simple=1&action=process&json=1&page_size=15&fields={Fields}";
        var (status, json) = await GetAsync("search", url, ct);
        if (status != LookupStatus.Found)
        {
            return new ProductSearch(status, []);
        }

        var products = (json?["products"]?.AsArray() ?? [])
            .Select(p => p is null ? null : ReadProduct(p, p["code"]?.ToString() ?? ""))
            .OfType<ProductInfo>()
            .ToList();
        return new ProductSearch(LookupStatus.Found, products);
    }

    /// <summary>
    /// One request, with a log line for how it went: the kind of lookup, its outcome, status and time, never the barcode
    /// or the words searched for.
    /// </summary>
    /// <param name="kind">"product" or "search".</param>
    private async Task<(LookupStatus, JsonNode?)> GetAsync(string kind, string url, CancellationToken ct)
    {
        var started = Stopwatch.GetTimestamp();
        int? code = null;
        void Log(LogLevel level, string outcome) =>
            log.Log(level, "Open Food Facts {Kind}: {Outcome}, status {Status}, {Ms} ms",
                kind, outcome, code is { } c ? c : "none", (long)Stopwatch.GetElapsedTime(started).TotalMilliseconds);
        try
        {
            using var response = await http.GetAsync(url, ct);
            code = (int)response.StatusCode;
            if (response.StatusCode == HttpStatusCode.NotFound)
            {
                Log(LogLevel.Information, "not found");
                return (LookupStatus.NotFound, null);
            }

            if (response.StatusCode == HttpStatusCode.TooManyRequests)
            {
                Log(LogLevel.Warning, "rate limited");
                return (LookupStatus.RateLimited, null);
            }

            if (!response.IsSuccessStatusCode)
            {
                Log(LogLevel.Warning, "error status");
                return (LookupStatus.Unavailable, null);
            }

            var json = JsonNode.Parse(await response.Content.ReadAsStringAsync(ct));
            Log(LogLevel.Information, "answered");
            return (LookupStatus.Found, json);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or System.Text.Json.JsonException)
        {
            Log(LogLevel.Warning, ex switch
            {
                HttpRequestException net => $"no answer ({net.HttpRequestError})",
                TaskCanceledException => ct.IsCancellationRequested ? "abandoned" : "timed out",
                _ => "unreadable answer",
            });
            return (LookupStatus.Unavailable, null);
        }
    }

    /// <summary>Null when the product lacks the energy, protein, carb and fat values needed to log it.</summary>
    internal static ProductInfo? ReadProduct(JsonNode product, string barcode)
    {
        if (product is not JsonObject || product["nutriments"] is not JsonObject n) return null;
        var kcal = Num(n["energy-kcal_100g"]);
        if (kcal is null && Num(n["energy-kj_100g"] ?? n["energy_100g"]) is { } kj)
        {
            kcal = Math.Round(kj / 4.184m, 1);
        }

        var protein = Num(n["proteins_100g"]);
        var carbs = Num(n["carbohydrates_100g"]);
        var fat = Num(n["fat_100g"]);
        if (kcal is null || protein is null || carbs is null || fat is null)
        {
            return null;
        }

        string? First(params string[] fields) => fields
            .Select(f => Text(product[f])?.Trim())
            .FirstOrDefault(v => !string.IsNullOrEmpty(v));
        var en = First("product_name_en", "generic_name_en");
        var bg = First("product_name_bg", "generic_name_bg");
        var primary = First("product_name", "generic_name");
        var name = en ?? primary ?? bg;
        var nameBg = bg ?? (primary is not null && primary.Any(c => c is >= 'А' and <= 'я' or 'Ё' or 'ё') ? primary : null);
        var brand = Text(product["brands"])?.Split(',')[0].Trim();
        brand = string.IsNullOrEmpty(brand) ? null : brand;

        // No name in any field (feedback #5, a Monster can): the brand and quantity stand in until a user names it.
        var stand = string.Join(' ', new[] { brand, product["quantity"]?.ToString().Trim() }.Where(v => !string.IsNullOrEmpty(v)));
        var per100 = new Per100g(kcal.Value, protein.Value, carbs.Value, fat.Value,
            Optional(n["fiber_100g"], 100), Optional(n["saturated-fat_100g"], Math.Min(fat.Value, 100.5m) + 0.5m));
        if (FoodMath.Validate(100, per100) is not null) return null;

        var serving = Num(product["serving_quantity"]) is { } s and >= FoodMath.MinGrams and <= FoodMath.MaxGrams ? s : (decimal?)null;
        return new ProductInfo(
            barcode,
            name ?? (brand is null ? $"Product {barcode}" : stand),
            brand,
            per100,
            serving,
            Unnamed: name is null,
            PieceGrams: UnitWeightText.PieceGrams(product["serving_size"]?.ToString(), serving),
            PackGrams: UnitWeightText.PackGrams(Num(product["product_quantity"]), product["product_quantity_unit"]?.ToString(), product["quantity"]?.ToString()),
            NameBg: nameBg,
            Category: FoodCategories.FromTags((product["categories_tags"] as JsonArray ?? []).Select(tag => tag?.ToString() ?? "")));
    }

    /// <summary>Some names are stored with HTML codes in them ("Кренвирши &amp;quot;Стара планина&amp;quot;").</summary>
    private static string? Text(JsonNode? node) => WebUtility.HtmlDecode(node?.ToString());

    /// <summary>A value that is not required to log the product; dropped when it is negative or above <paramref name="max"/>.</summary>
    private static decimal? Optional(JsonNode? node, decimal max) => Num(node) is { } v && v >= 0 && v <= max ? v : null;

    private static decimal? Num(JsonNode? node)
    {
        if (node is not JsonValue v)
        {
            return null;
        }

        var raw = v.TryGetValue<string>(out var s) ? s : v.ToJsonString();
        return decimal.TryParse(raw, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var parsed)
            ? Math.Round(parsed, 2)
            : null;
    }
}
