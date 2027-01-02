using System.Text.Json;
using System.Text.Json.Serialization;
using Plate.Core.Domain;
using Plate.Core.Nutrition;
using Plate.Core.Text;
using Plate.Web.Data;
using Microsoft.EntityFrameworkCore;

namespace Plate.Web.Features.Food;

public record LabelScanResult(int ScanId, LabelValues? Values, LocalText? Error);

public record LabelPhotoUpload(byte[] Bytes, int Width, int Height);

/// <summary>Reads one to three label photos, stores the scan with its photos, and records what the user saved (SPEC 6.6).</summary>
public class LabelScanService(AppDbContext db, ILabelReader reader, ICurrentUser currentUser, TimeProvider time)
{
    internal static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public Task<bool> IsAvailableAsync(CancellationToken ct) => reader.IsAvailableAsync(ct);

    public async Task<LabelScanResult> ReadAsync(IReadOnlyList<LabelPhotoUpload> photos, CancellationToken ct)
    {
        if (photos.Count is 0 or > LabelScanPhoto.MaxPerScan)
        {
            throw new ValidationException("Attach one to three photos.");
        }

        var images = new List<LabelImage>(photos.Count);
        foreach (var photo in photos)
        {
            if (photo.Bytes.Length > LabelScanPhoto.MaxBytes)
            {
                throw new ValidationException("That photo is too large.");
            }

            var type = ImageSniffer.ContentType(photo.Bytes) ?? throw new ValidationException("Attach a photo (JPEG, PNG or WebP).");
            var clean = ImageMetadata.Strip(photo.Bytes, type) ?? throw new ValidationException("Attach a photo (JPEG, PNG or WebP).");
            images.Add(new LabelImage(clean, type));
        }

        var started = time.GetTimestamp();
        // Not cancelled with the request: a second photo or leaving the page aborts it, but the model may already
        // have been paid for, and every read is recorded (SPEC 6.6). The reader's own timeouts bound the wait.
        var result = await reader.ReadAsync(images, CancellationToken.None);
        var outcome = result.Reading is { } reading ? LabelValues.Normalize(reading) : new LabelOutcome(null, result.Error);
        var scan = new LabelScan
        {
            UserId = currentUser.UserId ?? throw new InvalidOperationException("No signed-in user."),
            CreatedAt = time.GetUtcNow(),
            Model = string.IsNullOrEmpty(result.Model) ? "unknown" : result.Model,
            LatencyMs = (int)time.GetElapsedTime(started).TotalMilliseconds,
            Error = (result.Error ?? outcome.Error)?.ToString(),
            Reading = result.Raw is null ? null : ValidJson(result.Raw),
            Values = outcome.Values is null ? null : JsonSerializer.Serialize(StoredLabelValues.From(outcome.Values), Json),
            Photos = photos.Select((p, i) => new LabelScanPhoto
            {
                Position = i,
                ContentType = images[i].ContentType,
                Width = Math.Clamp(p.Width, 0, 10_000),
                Height = Math.Clamp(p.Height, 0, 10_000),
                Bytes = images[i].Bytes,
            }).ToList(),
        };
        db.LabelScans.Add(scan);
        await db.SaveChangesAsync(CancellationToken.None);
        return new LabelScanResult(scan.Id, outcome.Values, outcome.Error);
    }

    /// <summary>Links the saved food to its scan and notes whether any value was changed. A missing or foreign scan id is ignored.</summary>
    public async Task RecordSaveAsync(int? scanId, FoodItem saved, CancellationToken ct)
    {
        if (scanId is null || await db.LabelScans.SingleOrDefaultAsync(s => s.Id == scanId, ct) is not { Values: { } json } scan)
        {
            return;
        }

        var suggested = JsonSerializer.Deserialize<StoredLabelValues>(json, Json)!.ToValues();
        scan.FoodItemId = saved.Id;
        scan.Saved = JsonSerializer.Serialize(SavedLabelValues.From(saved), Json);
        scan.Edited = LabelValues.Edited(suggested, saved.Per100(), saved.DefaultServingGrams, saved.Unit);
        await db.SaveChangesAsync(ct);
    }

    /// <summary>jsonb only takes JSON; an unreadable answer is kept as a string inside an object.</summary>
    private static string ValidJson(string raw)
    {
        try
        {
            JsonDocument.Parse(raw).Dispose();
            return raw;
        }
        catch (JsonException)
        {
            return JsonSerializer.Serialize(new { unreadable = raw.Length > 2000 ? raw[..2000] : raw });
        }
    }
}

/// <summary>LabelValues as stored in LabelScan.Values: notes as their English text, since LocalText's arguments don't round-trip.</summary>
internal record StoredLabelValues(
    string? Name,
    string? Brand,
    decimal? Kcal,
    decimal? Protein,
    decimal? Carbs,
    decimal? Fat,
    decimal? SaturatedFat,
    decimal? Fiber,
    decimal? ServingGrams,
    LabelField Converted,
    string[] Notes,
    string[] Warnings,
    // Absent in scans stored before per-100 ml labels were kept, which were all read as per 100 g.
    [property: JsonPropertyName("unit"), JsonConverter(typeof(JsonStringEnumConverter<FoodUnit>))] FoodUnit Unit = FoodUnit.Grams,
    // Absent in scans stored before the model gave one.
    [property: JsonPropertyName("category"), JsonConverter(typeof(JsonStringEnumConverter<FoodCategory>))] FoodCategory? Category = null)
{
    public static StoredLabelValues From(LabelValues v) => new(v.Name, v.Brand, v.Kcal, v.Protein, v.Carbs, v.Fat, v.SaturatedFat, v.Fiber,
        v.ServingGrams, v.Converted, v.Notes.Select(n => n.ToString()).ToArray(), v.Warnings.Select(w => w.ToString()).ToArray(), v.Unit, v.Category);

    public LabelValues ToValues() => new(Name, Brand, Kcal, Protein, Carbs, Fat, SaturatedFat, Fiber, ServingGrams, Converted, [], [], Unit, Category);
}

/// <summary>What was saved from a scan, as stored in LabelScan.Saved. The names are fixed: rows from before keep theirs.</summary>
internal record SavedLabelValues(
    [property: JsonPropertyName("kcalPer100g")] decimal? Kcal,
    [property: JsonPropertyName("proteinPer100g")] decimal? Protein,
    [property: JsonPropertyName("carbsPer100g")] decimal? Carbs,
    [property: JsonPropertyName("fatPer100g")] decimal? Fat,
    [property: JsonPropertyName("saturatedFatPer100g")] decimal? SaturatedFat,
    [property: JsonPropertyName("fiberPer100g")] decimal? Fiber,
    [property: JsonPropertyName("defaultServingGrams")] decimal? ServingGrams,
    [property: JsonPropertyName("unit")] string? Unit,
    [property: JsonPropertyName("category")] string? Category = null)
{
    public static SavedLabelValues From(FoodItem f) =>
        new(f.KcalPer100g, f.ProteinPer100g, f.CarbsPer100g, f.FatPer100g, f.SaturatedFatPer100g, f.FiberPer100g, f.DefaultServingGrams, f.Unit.ToString(), f.Category?.ToString());
}
