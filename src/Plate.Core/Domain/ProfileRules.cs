using System.Globalization;
using Plate.Core.Text;

namespace Plate.Core.Domain;

public static class ProfileRules
{
    /// <summary>Returns an error message, or null when the profile is within the SPEC 5.7 limits.</summary>
    public static LocalText? Validate(UserProfile p, int currentYear)
    {
        if (string.IsNullOrWhiteSpace(p.DisplayName) || p.DisplayName.Trim().Length > ProfileLimits.MaxNameLength)
        {
            return new LocalText("Name must be 1 to {0} characters.", ProfileLimits.MaxNameLength);
        }

        if ((p.Sex is { } sex && !Enum.IsDefined(sex)) || !Enum.IsDefined(p.Goal) || (p.ActivityLevel is { } level && !Enum.IsDefined(level)))
        {
            return "Pick sex, goal and activity level from the list.";
        }

        return HeightError(p.HeightCm)
            ?? BirthYearError(p.BirthYear, currentYear)
            ?? MaintenanceError(p.InitialMaintenanceKcal)
            ?? RateError(p.Goal, p.TargetRatePercentPerWeek)
            ?? GoalWeightError(p.GoalWeightKg)
            ?? ProteinError(p.ProteinGramsPerKg)
            ?? IncrementError(p.DefaultWeightIncrementKg)
            ?? WorkingSetsError(p.DefaultWorkingSets)
            ?? RestError(p.DefaultRestSeconds)
            ?? TimeZoneError(p.TimeZoneId)
            ?? BarError(p.BarWeightKg)
            ?? ReminderError(p)
            ?? (p.PlatesKg.Any(w => !UserProfile.PlateChoicesKg.Contains(w)) ? new LocalText("Plate weights must be from the list.") : null);
    }

    public static LocalText? ReminderError(UserProfile p) =>
        (p.WeighInReminderDays & ~Reminders.WeekDays.All) != 0 || (p.WeighInReminder && p.WeighInReminderDays == Reminders.WeekDays.None)
            ? new LocalText("Pick at least one day for the reminder.")
            : null;

    public static LocalText? HeightError(int? heightCm) =>
        heightCm is < ProfileLimits.MinHeightCm or > ProfileLimits.MaxHeightCm
            ? new LocalText("Height must be between {0} and {1} cm.", ProfileLimits.MinHeightCm, ProfileLimits.MaxHeightCm)
            : null;

    public static LocalText? BirthYearError(int? birthYear, int currentYear) =>
        birthYear is { } y && (y < ProfileLimits.MinBirthYear(currentYear) || y > ProfileLimits.MaxBirthYear(currentYear))
            ? new LocalText("Birth year must be between {0} and {1} (age {2} to {3}).",
                ProfileLimits.MinBirthYear(currentYear), ProfileLimits.MaxBirthYear(currentYear), ProfileLimits.MinAgeYears, ProfileLimits.MaxAgeYears)
            : null;

    public static LocalText? WeightError(decimal? weightKg) =>
        weightKg is { } w && (w < ProfileLimits.MinWeightKg || w > ProfileLimits.MaxWeightKg)
            ? new LocalText("Weight must be between {0} and {1} kg.", Number(ProfileLimits.MinWeightKg), Number(ProfileLimits.MaxWeightKg))
            : null;

    /// <summary>A waist measurement within the limits.</summary>
    public static LocalText? WaistError(decimal? waistCm) =>
        waistCm is { } w && (w < ProfileLimits.MinWaistCm || w > ProfileLimits.MaxWaistCm)
            ? new LocalText("Waist must be between {0} and {1} cm.", Number(ProfileLimits.MinWaistCm), Number(ProfileLimits.MaxWaistCm))
            : null;

    public static LocalText? MaintenanceError(int? kcal) =>
        kcal is < ProfileLimits.MinMaintenanceKcal or > ProfileLimits.MaxMaintenanceKcal
            ? new LocalText("Starting maintenance must be between {0} and {1} kcal.", ProfileLimits.MinMaintenanceKcal, ProfileLimits.MaxMaintenanceKcal)
            : null;

    /// <summary>A cut or bulk needs a weekly rate (SPEC 5.7); empty would otherwise be saved as 0%, no change at all.</summary>
    public static LocalText? MissingRateError(Goal? goal, decimal? ratePercent) =>
        (goal is Goal.Cut or Goal.Bulk) && ratePercent is null ? new LocalText("Enter a weekly rate for a cut or bulk.") : null;

    public static LocalText? RateError(Goal goal, decimal ratePercent)
    {
        if (ratePercent < 0)
        {
            return "Rate can't be negative.";
        }

        return goal switch
        {
            Goal.Cut when ratePercent > ProfileLimits.MaxCutRatePercent => new LocalText("A cut can't be faster than {0}% of bodyweight per week.", Number(ProfileLimits.MaxCutRatePercent)),
            Goal.Bulk when ratePercent > ProfileLimits.MaxBulkRatePercent => new LocalText("A bulk can't be faster than {0}% of bodyweight per week.", Number(ProfileLimits.MaxBulkRatePercent)),
            _ => null,
        };
    }

    /// <summary>
    /// The same limits as a weigh-in. Which side of today's weight it is on isn't checked: once the goal is reached that
    /// changes from day to day, and every other setting would be refused with it.
    /// </summary>
    public static LocalText? GoalWeightError(decimal? goalWeightKg) =>
        goalWeightKg is { } w && (w < ProfileLimits.MinWeightKg || w > ProfileLimits.MaxWeightKg)
            ? new LocalText("Goal weight must be between {0} and {1} kg.", Number(ProfileLimits.MinWeightKg), Number(ProfileLimits.MaxWeightKg))
            : null;

    public static LocalText? ProteinError(decimal? gramsPerKg) =>
        gramsPerKg is { } g && (g < ProfileLimits.MinProteinGramsPerKg || g > ProfileLimits.MaxProteinGramsPerKg)
            ? new LocalText("Protein must be between {0} and {1} g per kg.", Number(ProfileLimits.MinProteinGramsPerKg), Number(ProfileLimits.MaxProteinGramsPerKg))
            : null;

    public static LocalText? IncrementError(decimal kg) =>
        kg < ProfileLimits.MinWeightIncrementKg || kg > ProfileLimits.MaxWeightIncrementKg
            ? new LocalText("Weight increase must be between {0} and {1} kg.", Number(ProfileLimits.MinWeightIncrementKg), Number(ProfileLimits.MaxWeightIncrementKg))
            : null;

    public static LocalText? WorkingSetsError(int sets) =>
        sets is < ProfileLimits.MinWorkingSets or > ProfileLimits.MaxWorkingSets
            ? new LocalText("Working sets must be between {0} and {1}.", ProfileLimits.MinWorkingSets, ProfileLimits.MaxWorkingSets)
            : null;

    public static LocalText? RestError(int seconds) =>
        seconds is < ProfileLimits.MinRestSeconds or > ProfileLimits.MaxRestSeconds
            ? new LocalText("Rest must be between {0} and {1} seconds.", ProfileLimits.MinRestSeconds, ProfileLimits.MaxRestSeconds)
            : null;

    public static bool IsValidTimeZone(string timeZoneId)
    {
        try
        {
            TimeZoneInfo.FindSystemTimeZoneById(timeZoneId);
            return true;
        }
        catch (Exception ex) when (ex is TimeZoneNotFoundException or InvalidTimeZoneException)
        {
            return false;
        }
    }

    private static LocalText? TimeZoneError(string timeZoneId) =>
        IsValidTimeZone(timeZoneId) ? null : new LocalText("Unknown time zone.");

    public static LocalText? BarError(decimal kg) =>
        kg < ProfileLimits.MinBarWeightKg || kg > ProfileLimits.MaxBarWeightKg
            ? new LocalText("Bar weight must be between {0} and {1} kg.", Number(ProfileLimits.MinBarWeightKg), Number(ProfileLimits.MaxBarWeightKg))
            : null;

    private static string Number(decimal value) => value.ToString("0.##", CultureInfo.InvariantCulture);
}
