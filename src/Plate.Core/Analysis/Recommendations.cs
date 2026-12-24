using System.Globalization;
using Plate.Core.Domain;
using Plate.Core.Nutrition;
using Plate.Core.Text;

namespace Plate.Core.Analysis;

/// <summary>What a recommendation is about; each has its rule in <see cref="Recommendations.For"/>.</summary>
public enum RecommendationKind
{
    WeighMoreOften,
    LogMoreDays,
    GoalReached,
    Underweight,
    ObesityOnBulk,
    LosingTooFast,
    TargetRaised,
    LosingTooSlowly,
    GainingTooFast,
    GainingTooSlowly,
    NotSteady,
    ProteinLow,
    TrainMoreOften,
    OnTrack,
}

/// <param name="Advice">What to do.</param>
/// <param name="Reason">Why: the person's own figures and the limit they are compared with.</param>
public record Recommendation(RecommendationKind Kind, LocalText Advice, LocalText Reason);

/// <summary>What the rules look at. Null is a figure that isn't known, and a rule that needs it says nothing.</summary>
/// <param name="PlanDays">Days since the goal or its pace last changed, or since the last diet break; null when never. The weigh-ins from before say nothing about the plan.</param>
/// <param name="OnDietBreak">A planned break at maintenance, when the weight isn't meant to move.</param>
/// <param name="Bmi">Null for people under 20, whom the categories don't fit.</param>
/// <param name="Line">The regression line of the last four weeks (<see cref="GoalForecast.RecentLine"/>).</param>
/// <param name="WeighIns">Weigh-ins in the last four weeks.</param>
/// <param name="LoggedDays">Of the last 7 full days, those with food logged.</param>
/// <param name="Kcal">The average of those days, and so is <paramref name="ProteinG"/>.</param>
/// <param name="NeedKcal">The daily need the target was worked out from.</param>
/// <param name="FloorApplied">The target was raised to the minimum (SPEC 5.6), so eating to it is slower than the planned rate.</param>
/// <param name="Workouts">Finished workouts in the last four weeks.</param>
public record RecommendationInput(
    Goal Goal,
    decimal TargetRatePercent,
    DateOnly Today,
    decimal? GoalKg = null,
    int? PlanDays = null,
    bool OnDietBreak = false,
    decimal? Bmi = null,
    TrendLine? Line = null,
    int WeighIns = 0,
    int LoggedDays = 0,
    decimal? Kcal = null,
    int? TargetKcal = null,
    int? NeedKcal = null,
    bool FloorApplied = false,
    decimal? ProteinG = null,
    int? ProteinMinG = null,
    int Workouts = 0);

/// <summary>
/// Recommendations by rule (SPEC 5.13): each rule compares a figure of the person with a fixed limit and gives its
/// reason with both. The order is their importance. No model takes part, so the same figures always give the same advice.
/// </summary>
public static class Recommendations
{
    public const int MinLoggedDays = 5;
    public const int Weeks = 4;
    public const int MinWorkoutsPerWeek = 2;

    /// <summary>A weekly change under half the planned one is too slow, and over one and a half times it is too fast.</summary>
    public const decimal SlowTimesTarget = 0.5m;
    public const decimal FastTimesTarget = CutCheck.FastLossTimesTarget;

    /// <summary>In % of the weight a week. Gaining faster than this adds mostly fat.</summary>
    public const decimal FastGainPercentPerWeek = 0.5m;

    /// <summary>While maintaining, a change up to this is not worth acting on.</summary>
    public const decimal SteadyPercentPerWeek = 0.25m;

    /// <summary>Eating within 5% of the target counts as eating to it.</summary>
    public const decimal TargetTolerance = 0.05m;

    /// <summary>A plan is judged once the regression line has only its own days: before that the line still shows the old one.</summary>
    public const int MinPlanDays = GoalForecast.WindowDays;

    /// <summary>Losing too fast is said earlier. The first two weeks don't count, because water goes first, and quickly.</summary>
    public const int MinPlanDaysForFastLoss = 14;

    /// <summary>Goes through the rules in order and returns those that apply, the most important first.</summary>
    public static IReadOnlyList<Recommendation> For(RecommendationInput x)
    {
        var list = new List<Recommendation>();
        void Add(RecommendationKind kind, LocalText advice, LocalText reason) => list.Add(new Recommendation(kind, advice, reason));

        if (x.Bmi < BodyMassIndex.UnderweightBelow && x.Goal != Goal.Bulk)
        {
            Add(RecommendationKind.Underweight,
                x.Goal == Goal.Cut ? new LocalText("Stop cutting and choose Maintain or Bulk.") : new LocalText("Choose Bulk and gain a little, slowly."),
                new LocalText("Your BMI is {0}. Under 18.5 is underweight.", One(x.Bmi.Value)));
        }

        if (x.Bmi >= BodyMassIndex.ObesityFrom && x.Goal == Goal.Bulk)
        {
            Add(RecommendationKind.ObesityOnBulk, new LocalText("Choose Cut or Maintain before you bulk."),
                new LocalText("Your BMI is {0}. From 30 up, more weight raises the risk of heart disease and diabetes.", One(x.Bmi.Value)));
        }

        // The goal itself is wrong for this weight, so advice on how to follow it would contradict the one above.
        var wrongGoal = list.Count > 0;

        if (x.Line is null)
        {
            Add(RecommendationKind.WeighMoreOften, new LocalText("Weigh yourself at least 3 times a week, in the morning."),
                new LocalText("Weigh-ins in the last 4 weeks: {0}. The forecast needs at least {1}, over 2 weeks or more.", x.WeighIns, GoalForecast.MinWeighIns));
        }

        if (x.LoggedDays < MinLoggedDays)
        {
            Add(RecommendationKind.LogMoreDays, new LocalText("Log everything you eat, every day."),
                new LocalText("Days with food logged in the last week: {0} of 7. With fewer than {1} the averages don't show how you really eat.", x.LoggedDays, MinLoggedDays));
        }

        // With fewer logged days the averages don't show how the person eats, as the advice above says, so nothing follows from them.
        if (x.LoggedDays < MinLoggedDays)
        {
            x = x with { Kcal = null, ProteinG = null };
        }

        if (!wrongGoal && WeightRule(x) is { } weight)
        {
            list.Add(weight);
        }

        if (x.ProteinG is { } protein && x.ProteinMinG is { } minimum && Math.Round(protein, MidpointRounding.AwayFromZero) < minimum)
        {
            Add(RecommendationKind.ProteinLow, new LocalText("Eat about {0} g more protein a day.", Math.Max(5, RoundTo(minimum - protein, 5))),
                new LocalText("You average {0} g and your minimum is {1} g. Protein keeps the muscle you have and builds new.", Math.Round(protein, MidpointRounding.AwayFromZero), minimum));
        }

        if (x.Workouts < MinWorkoutsPerWeek * Weeks)
        {
            Add(RecommendationKind.TrainMoreOften, new LocalText("Train at least {0} times a week.", MinWorkoutsPerWeek),
                new LocalText("Workouts in the last 4 weeks: {0}. The World Health Organization recommends strength training on 2 or more days a week.", x.Workouts));
        }

        return list;
    }

    /// <summary>
    /// The one shown on Today: the most important that asks for a change. On a cut, the pace and the protein are left to the
    /// check-ins there (<see cref="CutCheck"/>), which say the same and can be dismissed for a week.
    /// </summary>
    public static Recommendation? ForToday(IEnumerable<Recommendation> all, Goal goal) => all.FirstOrDefault(r =>
        r.Kind != RecommendationKind.OnTrack
        && !(goal == Goal.Cut && r.Kind is (RecommendationKind.LosingTooFast or RecommendationKind.ProteinLow)));

    /// <summary>At most one recommendation about the weight: the goal is reached, or the pace is wrong, or it is right.</summary>
    private static Recommendation? WeightRule(RecommendationInput x)
    {
        if (x.Line is not { } line || line.On(x.Today) is not (> 0 and var now) || x.OnDietBreak)
        {
            return null;
        }

        if (x.GoalKg is { } goalKg && (x.Goal == Goal.Cut && now <= goalKg || x.Goal == Goal.Bulk && now >= goalKg))
        {
            return new Recommendation(RecommendationKind.GoalReached, new LocalText("Choose Maintain: you are at your goal weight."),
                new LocalText("By your weigh-ins you are at {0} kg, and the goal is {1} kg.", One(now), One(goalKg)));
        }

        // Signed, in % of the weight a week: a cut is planned as a minus.
        var change = line.Slope * 7m / now * 100m;
        var planned = x.Goal switch { Goal.Cut => -x.TargetRatePercent, Goal.Bulk => x.TargetRatePercent, _ => 0m };
        var pace = new LocalText("Your weight changes by {0}% a week, and the plan is {1}%.", Signed(change), Signed(planned));
        // What to eat more (+) or less (-) a day to get from this pace to the planned one.
        var kcal = Math.Max(50, RoundTo(Math.Abs(GoalTargets.DailyAdjustment(now, planned - change)), 50));
        var overTarget = x.Kcal is { } eaten && x.TargetKcal is { } target && Math.Abs(eaten - target) > target * TargetTolerance ? eaten - target : 0m;

        var losingTooFast = x.Goal == Goal.Cut && -change > CutCheck.FastLossPercentPerWeek && -change > FastTimesTarget * x.TargetRatePercent;
        if (x.PlanDays < (losingTooFast ? MinPlanDaysForFastLoss : MinPlanDays))
        {
            return null;
        }

        switch (x.Goal)
        {
            case Goal.Cut when losingTooFast:
                return new Recommendation(RecommendationKind.LosingTooFast,
                    new LocalText("Eat about {0} kcal more a day.", kcal),
                    new LocalText("Your weight changes by {0}% a week, and the plan is {1}%. Losing over 1% a week costs muscle too.", Signed(change), Signed(planned)));

            // The target is the minimum, so the planned pace was never possible: judged by the pace the target allows.
            case Goal.Cut when -change < SlowTimesTarget * x.TargetRatePercent && x is { FloorApplied: true, NeedKcal: { } need, TargetKcal: { } floor }
                && Math.Max(0, GoalTargets.RatePercent(now, need - floor)) is var possible
                && !(-change < SlowTimesTarget * possible && (overTarget > 0 || possible + change > SteadyPercentPerWeek)):
                var slower = Math.Floor(possible / 0.05m) * 0.05m;
                return new Recommendation(RecommendationKind.TargetRaised,
                    slower > 0 ? new LocalText("Choose a slower rate, about {0}% a week.", slower.ToString("0.##", CultureInfo.InvariantCulture)) : new LocalText("Choose Maintain: your target can't go any lower."),
                    new LocalText("Your target was raised to the {0} kcal minimum. With a daily need of {1} kcal that is about {2}% a week, and the plan is {3}%.",
                        floor, need, Signed(-possible), Signed(planned)));

            case Goal.Cut when -change < SlowTimesTarget * x.TargetRatePercent:
                return new Recommendation(RecommendationKind.LosingTooSlowly,
                    overTarget > 0 ? new LocalText("Eat to your target: about {0} kcal less a day.", RoundTo(overTarget, 10)) : new LocalText("Check what isn't logged: oil, drinks, bites between meals."),
                    pace);

            case Goal.Bulk when change > FastGainPercentPerWeek && change > FastTimesTarget * x.TargetRatePercent:
                return new Recommendation(RecommendationKind.GainingTooFast, new LocalText("Eat about {0} kcal less a day.", kcal),
                    new LocalText("Your weight changes by {0}% a week, and the plan is {1}%. Over 0.5% a week most of the gain is fat.", Signed(change), Signed(planned)));

            case Goal.Bulk when change < SlowTimesTarget * x.TargetRatePercent:
                return new Recommendation(RecommendationKind.GainingTooSlowly,
                    overTarget < 0 ? new LocalText("Eat to your target: about {0} kcal more a day.", RoundTo(-overTarget, 10)) : new LocalText("Eat about {0} kcal more a day.", kcal),
                    pace);

            case Goal.Maintain when Math.Abs(change) > SteadyPercentPerWeek:
                return new Recommendation(RecommendationKind.NotSteady,
                    change > 0 ? new LocalText("Eat about {0} kcal less a day.", kcal) : new LocalText("Eat about {0} kcal more a day.", kcal),
                    new LocalText("Your goal is to maintain, and your weight changes by {0}% a week. Up to {1}% is normal.", Signed(change), SteadyPercentPerWeek.ToString(CultureInfo.InvariantCulture)));

            case Goal.Maintain:
                return new Recommendation(RecommendationKind.OnTrack, new LocalText("Keep going as you are."),
                    new LocalText("Your weight is steady: {0}% a week.", Signed(change)));

            default:
                return new Recommendation(RecommendationKind.OnTrack, new LocalText("Keep going as you are."), pace);
        }
    }

    private static string One(decimal value) => Math.Round(value, 1, MidpointRounding.AwayFromZero).ToString("0.#", CultureInfo.InvariantCulture);

    private static string Signed(decimal percent) =>
        Math.Round(percent, 2, MidpointRounding.AwayFromZero).ToString("+0.##;−0.##;0", CultureInfo.InvariantCulture);

    private static int RoundTo(decimal value, int step) => (int)Math.Round(value / step, MidpointRounding.AwayFromZero) * step;
}
