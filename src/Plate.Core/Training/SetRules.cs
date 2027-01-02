using Plate.Core.Text;

namespace Plate.Core.Training;

public static class SetRules
{
    public const decimal MaxWeightKg = 9999.99m;
    public const int MaxReps = 200;
    public const int MaxSeconds = 3600;

    /// <summary>Returns an error message, or null if the set is valid.</summary>
    /// <param name="amount">Repetitions, or seconds when the set is timed.</param>
    public static LocalText? Validate(decimal weightKg, int amount, decimal? rpe, bool timed = false)
    {
        if (weightKg < 0 || weightKg > MaxWeightKg)
        {
            return "Weight must be between 0 and 9999.99 kg.";
        }

        if (decimal.Round(weightKg, 2) != weightKg)
        {
            return "Weight can have at most two decimal places.";
        }

        if (timed && (amount < 1 || amount > MaxSeconds))
        {
            return new LocalText("Time must be between 1 and {0} seconds.", MaxSeconds);
        }

        if (!timed && (amount < 0 || amount > MaxReps))
        {
            return new LocalText("Reps must be between 0 and {0}.", MaxReps);
        }

        if (rpe is { } r && (r < Effort.Easiest || r > Effort.Hardest || r % Effort.Step != 0))
        {
            return "Effort must be between 5 and 10 in steps of 0.5.";
        }

        return null;
    }
}
