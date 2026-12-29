using System.Text.Json;
using Plate.Core.Analysis;
using Plate.Web.Features.Body;

namespace Plate.Web.Features.Analysis;

/// <summary>A row of bars by day, week or month. A null leaves a gap.</summary>
public record ChartSeries(IReadOnlyList<string> Labels, IReadOnlyList<decimal?> Values);

/// <param name="Raw">The weigh-ins.</param>
/// <param name="Average">Their 7-day average.</param>
/// <param name="Line">The regression line, between the first weigh-in and the last.</param>
public record WeightSeries(IReadOnlyList<string> Labels, IReadOnlyList<decimal?> Raw, IReadOnlyList<decimal?> Average, IReadOnlyList<decimal?> Line);

/// <summary>In grams.</summary>
public record MacroSeries(IReadOnlyList<string> Labels, IReadOnlyList<decimal?> Protein, IReadOnlyList<decimal?> Carbs, IReadOnlyList<decimal?> Fat);

/// <summary>What the report's charts draw (SPEC 5.14), which progress.js reads from the page as JSON.</summary>
/// <param name="Shares">% of the calories: protein, carbs, fat. Null when no food was logged.</param>
/// <param name="Training">Kilograms by week or month.</param>
public record ReportCharts(
    WeightSeries Weight,
    ChartSeries Balance,
    ChartSeries OffTarget,
    MacroSeries Macros,
    IReadOnlyList<decimal>? Shares,
    ChartSeries Training)
{
    public string ToJson() => JsonSerializer.Serialize(this, JsonSerializerOptions.Web);

    public static ReportCharts From(PeriodReport report)
    {
        // Every chart has a place for each day (or week, or month) of the period, so a gap in the data is a gap in the chart.
        var days = report.Days.Select(d => d.Date).ToList();
        var dayLabels = days.Select(Ui.DayMonth).ToList();
        var by = report.Query.By;
        var starts = by.Between(report.From, report.To);
        var labels = Labels(starts, by);

        List<decimal?> ByDay(IEnumerable<DayValue> values)
        {
            var known = values.ToDictionary(v => v.Date, v => decimal.Round(v.Value, 2));
            return days.Select(d => known.TryGetValue(d, out var v) ? v : (decimal?)null).ToList();
        }

        ChartSeries Mean(Func<CalorieDay, decimal?> value)
        {
            var known = Statistics.Means(report.Logged.Where(d => value(d) is not null).Select(d => new DayValue(d.Date, value(d)!.Value)), by)
                .ToDictionary(v => v.Date, v => Whole(v.Value));
            return new ChartSeries(labels, starts.Select(d => known.TryGetValue(d, out var v) ? v : (decimal?)null).ToList());
        }

        var food = report.FoodGroups.ToDictionary(g => g.Start);
        List<decimal?> Macro(Func<FoodGroup, decimal> value) =>
            starts.Select(d => food.TryGetValue(d, out var g) ? Whole(value(g)) : (decimal?)null).ToList();

        var line = report.Line is { } fitted
            ? days.Where(d => d >= report.WeighIns[0].Date && d <= report.WeighIns[^1].Date).Select(d => new DayValue(d, fitted.On(d)))
            : [];
        var shares = report.Statistics.Shares;
        return new ReportCharts(
            new WeightSeries(dayLabels, ByDay(report.WeighIns), ByDay(report.Average), ByDay(line)),
            Mean(PeriodReport.Balance),
            Mean(PeriodReport.OffTarget),
            new MacroSeries(labels, Macro(g => g.ProteinG), Macro(g => g.CarbsG), Macro(g => g.FatG)),
            shares is null ? null : [Whole(shares.Protein), Whole(shares.Carbs), Whole(shares.Fat)],
            new ChartSeries(Labels(report.TrainingGroups.Select(g => g.Start), by), report.TrainingGroups.Select(g => (decimal?)Whole(g.TonnageKg)).ToList()));
    }

    /// <summary>Halves go up, as in the numbers next to the charts.</summary>
    public static decimal Whole(decimal value) => decimal.Round(value, MidpointRounding.AwayFromZero);

    private static List<string> Labels(IEnumerable<DateOnly> starts, PeriodGrouping by) =>
        starts.Select(d => Label(d, by)).ToList();

    /// <summary>What a day, a week or a month is called in the charts and the table.</summary>
    public static string Label(DateOnly start, PeriodGrouping by) => by == PeriodGrouping.Month ? Ui.ShortMonth(start) : Ui.DayMonth(start);
}
