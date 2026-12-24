using Plate.Core.Domain;
using Plate.Web.Data;
using Plate.Web.Features.Food;
using Plate.Web.Features.Profile;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Plate.Web.Features.Body;

/// <summary>A measurement as typed in the form; null is a field left empty.</summary>
public record MeasurementInput(DateOnly? Date, decimal? WeightKg, decimal? WaistCm);

/// <summary>Up to <see cref="MeasurementService.PageSize"/> measurements, newest first.</summary>
/// <param name="Before">Only days before this one are shown; null on the first page.</param>
public record MeasurementPage(IReadOnlyList<BodyweightEntry> Measurements, DateOnly? Before, bool HasOlder);

/// <summary>
/// The history of measurements (SPEC 7, Measurements): adding, changing and deleting a day's weight and waist. The weight field on
/// Today writes the same table through <see cref="BodyweightService"/>, and one day has one measurement in both.
/// </summary>
public class MeasurementService(AppDbContext db, ICurrentUser currentUser, ProfileService profiles, NutritionTargets targets)
{
    public const int PageSize = 100;

    /// <summary>The first day a measurement can be for, the same as for food.</summary>
    public static readonly DateOnly Earliest = FoodDays.Earliest;

    /// <summary>A page of the history, the newest first.</summary>
    public async Task<MeasurementPage> ListAsync(DateOnly? before, CancellationToken ct)
    {
        // One more than a page holds, to know whether there are older ones.
        var rows = await db.Bodyweights.AsNoTracking()
            .Where(m => before == null || m.Date < before)
            .OrderByDescending(m => m.Date)
            .Take(PageSize + 1)
            .ToListAsync(ct);
        return new MeasurementPage(rows.Take(PageSize).ToList(), before, rows.Count > PageSize);
    }

    /// <summary>One of the user's measurements, or not found; the query filter hides those of others.</summary>
    public async Task<BodyweightEntry> GetAsync(int id, CancellationToken ct) =>
        await db.Bodyweights.SingleOrDefaultAsync(m => m.Id == id, ct) ?? throw new NotFoundException();

    /// <summary>The day a new measurement is most likely for: today, or the last day without one when today has it.</summary>
    public async Task<DateOnly> FreeDayAsync(CancellationToken ct)
    {
        var measured = await db.Bodyweights.Select(m => m.Date).ToHashSetAsync(ct);
        var day = await profiles.TodayAsync(ct);
        while (measured.Contains(day))
        {
            day = day.AddDays(-1);
        }

        return day;
    }

    /// <summary>Saves a measurement for a day without one.</summary>
    public Task<BodyweightEntry> AddAsync(MeasurementInput input, CancellationToken ct) =>
        SaveAsync(new BodyweightEntry { UserId = currentUser.UserId ?? throw new InvalidOperationException("No signed-in user.") }, input, ct);

    /// <summary>Changes a measurement, also to another free day.</summary>
    public async Task<BodyweightEntry> UpdateAsync(int id, MeasurementInput input, CancellationToken ct) =>
        await SaveAsync(await GetAsync(id, ct), input, ct);

    /// <summary>Deletes a measurement. The targets of past days are stored first, so they don't change with it.</summary>
    public async Task DeleteAsync(int id, CancellationToken ct)
    {
        var measurement = await GetAsync(id, ct);
        await targets.CaptureHistoryAsync(ct);
        db.Bodyweights.Remove(measurement);
        await db.SaveChangesAsync(ct);
    }

    /// <summary>
    /// Checks what was typed and saves it in the row, new or existing. A day that already has another measurement is
    /// refused, not replaced, so a wrong date can't erase an old one.
    /// </summary>
    private async Task<BodyweightEntry> SaveAsync(BodyweightEntry measurement, MeasurementInput input, CancellationToken ct)
    {
        var date = input.Date ?? throw new ValidationException("Enter a date.");
        var weight = input.WeightKg ?? throw new ValidationException("Enter a weight.");
        if (date < Earliest || date > await profiles.TodayAsync(ct))
        {
            throw new ValidationException("Choose a day between 1 January 2000 and today.");
        }

        if ((ProfileRules.WeightError(weight) ?? ProfileRules.WaistError(input.WaistCm)) is { } error)
        {
            throw new ValidationException(error);
        }

        var taken = new ValidationException("This day already has a measurement. Open it from the list to change it.");
        if (await db.Bodyweights.AnyAsync(m => m.Date == date && m.Id != measurement.Id, ct))
        {
            throw taken;
        }

        // The targets of days before today were worked out from the weights known then, and they keep them.
        await targets.CaptureHistoryAsync(ct);
        measurement.Date = date;
        measurement.WeightKg = decimal.Round(weight, 2);
        measurement.WaistCm = input.WaistCm is { } waist ? decimal.Round(waist, 1) : null;
        if (measurement.Id == 0)
        {
            db.Bodyweights.Add(measurement);
        }

        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException ex) when (ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
        {
            // Another request saved the same day after the check above.
            db.Entry(measurement).State = EntityState.Detached;
            throw taken;
        }

        return measurement;
    }
}
