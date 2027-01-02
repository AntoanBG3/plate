namespace Plate.Core.Training;

/// <param name="Percent">The share of the estimated 1RM the weight was rounded from.</param>
/// <param name="Reps">The most repetitions the estimate allows at that weight.</param>
public record LoadRow(int Percent, decimal WeightKg, int Reps);

/// <summary>What to put on the bar for fewer or more repetitions than usual, from an estimated 1RM (SPEC 5.2).</summary>
public static class LoadTable
{
    /// <summary>From 95% down to 60%, rounded to the increment. A weight two shares round to is listed once.</summary>
    public static IReadOnlyList<LoadRow> For(decimal e1rmKg, decimal incrementKg)
    {
        var rows = new List<LoadRow>();
        if (e1rmKg <= 0 || incrementKg <= 0)
        {
            return rows;
        }

        for (var percent = 95; percent >= 60; percent -= 5)
        {
            var weight = Progression.RoundNearest(e1rmKg * percent / 100, incrementKg);
            if (weight > 0 && weight <= e1rmKg && rows.All(r => r.WeightKg != weight))
            {
                // Epley turned round, and never more than it allows.
                rows.Add(new LoadRow(percent, weight, Math.Max(1, (int)Math.Floor(30 * (e1rmKg - weight) / weight))));
            }
        }

        return rows;
    }
}
