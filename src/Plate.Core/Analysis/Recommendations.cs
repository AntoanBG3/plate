using System.Globalization;
using Plate.Core.Analytics;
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
    GoalWeightTooLow,
    EatingTooLittle,
    LosingTooFast,
    TargetRaised,
    LosingTooSlowly,
    GainingTooFast,
    GainingTooSlowly,
    NotSteady,
    ProteinLow,
    TrainMoreOften,
    MuscleNeglected,
    FatLow,
    FiberLow,
    SaturatedFatHigh,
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
/// <param name="AdultHeightCm">For the BMI of the goal weight; null for people under 20, as for <paramref name="Bmi"/>.</param>
/// <param name="WeighIns">Weigh-ins in the last four weeks.</param>
/// <param name="WeighInsLastWeek">Those of the last 7 days, today included.</param>
/// <param name="DaysSinceWeighIn">Since the last weigh-in; null without any.</param>
/// <param name="LoggedDays">Of the last 7 full days, those with food logged.</param>
/// <param name="LoggedInARow">The logged days up to and including yesterday without a gap (<see cref="Recommendations.DaysInARow"/>).</param>
/// <param name="Kcal">The average of those days, and so is <paramref name="ProteinG"/>.</param>
/// <param name="NeedKcal">The daily need the target was worked out from.</param>
/// <param name="FloorApplied">The target was raised to the minimum (SPEC 5.6), so eating to it is slower than the planned rate.</param>
/// <param name="MinKcal">The lowest target the app sets for the person (SPEC 5.6).</param>
/// <param name="Macros">Today's targets for fat, fiber and saturated fat.</param>
/// <param name="FatG">The average of the logged days.</param>
/// <param name="FiberG">The average of the days on which it is known well enough (SPEC 5.8); null with fewer than <see cref="Recommendations.MinLoggedDays"/> of them. So is <paramref name="SaturatedFatG"/>.</param>
/// <param name="Workouts">Finished workouts in the last four weeks.</param>
/// <param name="WorkoutsLastWeek">Those of the last 7 days, today included.</param>
/// <param name="SetsPerWeek">Working sets a week for each muscle in the same four weeks (<see cref="WeeklyVolume.PerWeek"/>); null without any.</param>
public record RecommendationInput(
    Goal Goal,
    decimal TargetRatePercent,
    DateOnly Today,
    decimal? GoalKg = null,
    int? PlanDays = null,
    bool OnDietBreak = false,
    decimal? Bmi = null,
    TrendLine? Line = null,
    int? AdultHeightCm = null,
    int WeighIns = 0,
    int WeighInsLastWeek = 0,
    int? DaysSinceWeighIn = null,
    int LoggedDays = 0,
    int LoggedInARow = 0,
    decimal? Kcal = null,
    int? TargetKcal = null,
    int? NeedKcal = null,
    bool FloorApplied = false,
    decimal? ProteinG = null,
    int? ProteinMinG = null,
    int? MinKcal = null,
    MacroTarget? Macros = null,
    decimal? FatG = null,
    decimal? FiberG = null,
    decimal? SaturatedFatG = null,
    int Workouts = 0,
    int WorkoutsLastWeek = 0,
    IReadOnlyDictionary<Muscle, decimal>? SetsPerWeek = null);

/// <summary>
/// Recommendations by rule (SPEC 5.13): each rule compares a figure of the person with a fixed limit and gives its
/// reason with both. Advice to weigh in, log or train more isn't given to someone who already did so in the last week.
/// The order is their importance. No model takes part, so the same figures always give the same advice.
/// </summary>
public static class Recommendations
{
    public const int MinLoggedDays = 5;
    public const int Weeks = 4;
    public const int MinWorkoutsPerWeek = 2;

    /// <summary>As the advice asks for. Whoever weighed in this often in the last week already follows it.</summary>
    public const int MinWeighInsPerWeek = 3;

    /// <summary>Whoever logged the last three days has taken it up, even when the days before are empty.</summary>
    public const int LoggingAgainDays = 3;

    /// <summary>Iversen et al. 2021 give four sets a week as the least for a large muscle group.</summary>
    public const int MinSetsPerWeek = 4;

    /// <summary>The small ones (arms, calves, abs) are left out: skipping them is a choice, and most exercises work them too.</summary>
    public static readonly IReadOnlyList<Muscle> LargeMuscles = [Muscle.Back, Muscle.Chest, Muscle.Quads, Muscle.Hamstrings, Muscle.Glutes, Muscle.Shoulders];

    /// <summary>A weekly change under half the planned one is too slow, and over one and a half times it is too fast.</summary>
    public const decimal SlowTimesTarget = 0.5m;
    public const decimal FastTimesTarget = CutCheck.FastLossTimesTarget;

    /// <summary>In % of the weight a week. Gaining faster than this adds mostly fat.</summary>
    public const decimal FastGainPercentPerWeek = 0.5m;

    /// <summary>While maintaining, a change up to this is not worth acting on.</summary>
    public const decimal SteadyPercentPerWeek = 0.25m;

    /// <summary>Eating within 5% of the target counts as eating to it.</summary>
    public const decimal TargetTolerance = 0.05m;

    /// <summary>Fat, fiber and saturated fat this close to their limit are as good as on it: the limits themselves are round figures.</summary>
    public const decimal NutrientTolerance = 0.10m;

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
                x.Goal == Goal.Cut ? new LocalText("Stop cutting: choose Bulk and gain a little, slowly.") : new LocalText("Choose Bulk and gain a little, slowly."),
                new LocalText("Your BMI is {0}. Under 18.5 is underweight.", One(x.Bmi.Value)));
        }

        if (x.Bmi >= BodyMassIndex.ObesityFrom && x.Goal == Goal.Bulk)
        {
            Add(RecommendationKind.ObesityOnBulk, new LocalText("Choose Cut or Maintain before you bulk."),
                new LocalText("Your BMI is {0}. From 30 up, more weight raises the risk of heart disease and diabetes.", One(x.Bmi.Value)));
        }

        // The goal itself is wrong for this weight, so advice on how to follow it would contradict the one above.
        var wrongGoal = list.Count > 0;

        if (!wrongGoal && x is { Goal: Goal.Cut, GoalKg: { } goalKg, AdultHeightCm: { } height } && BodyMassIndex.Of(goalKg, height) is var goalBmi and < BodyMassIndex.UnderweightBelow)
        {
            Add(RecommendationKind.GoalWeightTooLow, new LocalText("Choose a goal weight of at least {0} kg.", One(BodyMassIndex.NormalWeight(height).FromKg)),
                new LocalText("At {0} kg your BMI would be {1}. Under 18.5 is underweight.", One(goalKg), One(goalBmi)));
        }

        var weighInAdvice = new LocalText("Weigh yourself at least {0} times a week, in the morning.", MinWeighInsPerWeek);
        if (x.WeighIns < GoalForecast.MinWeighIns)
        {
            if (x.WeighInsLastWeek < MinWeighInsPerWeek)
            {
                Add(RecommendationKind.WeighMoreOften, weighInAdvice,
                    new LocalText("Weigh-ins in the last 4 weeks: {0}. It takes at least {1} to see where your weight is going.", x.WeighIns, GoalForecast.MinWeighIns));
            }
        }
        else if (x.DaysSinceWeighIn is > GoalForecast.MaxDaysSinceWeighIn and var days)
        {
            Add(RecommendationKind.WeighMoreOften, weighInAdvice,
                new LocalText("Days since your last weigh-in: {0}. Without new ones there is no telling where your weight is going.", days));
            x = x with { Line = null };
        }

        if (x.LoggedDays < MinLoggedDays)
        {
            if (x.LoggedInARow < LoggingAgainDays)
            {
                Add(RecommendationKind.LogMoreDays, new LocalText("Log everything you eat, every day."),
                    new LocalText("Days with food logged in the last week: {0} of 7. With fewer than {1} the averages don't show how you really eat.", x.LoggedDays, MinLoggedDays));
            }

            // With fewer logged days the averages don't show how the person eats, as the advice above says, so nothing follows from them.
            x = x with { Kcal = null, ProteinG = null, FatG = null, FiberG = null, SaturatedFatG = null };
        }

        // The verdicts on the pace already say to eat more, or to look for food that isn't logged. The others don't speak of food.
        var weight = wrongGoal ? null : WeightRule(x);
        if (EatsTooLittle(x) && weight is null or { Kind: RecommendationKind.OnTrack or RecommendationKind.GoalReached or RecommendationKind.TargetRaised })
        {
            Add(RecommendationKind.EatingTooLittle, new LocalText("Eat at least {0} kcal a day.", x.MinKcal!),
                new LocalText("You average {0} kcal. Under {1} kcal it is hard to get everything the body needs. If you do eat more, log all of it.", Whole(x.Kcal!.Value), x.MinKcal!));
        }

        if (weight is not null && !(weight.Kind == RecommendationKind.OnTrack && list.Any(r => r.Kind is RecommendationKind.GoalWeightTooLow or RecommendationKind.EatingTooLittle)))
        {
            list.Add(weight);
        }

        if (x.ProteinG is { } protein && x.ProteinMinG is { } minimum && Math.Round(protein, MidpointRounding.AwayFromZero) < minimum)
        {
            Add(RecommendationKind.ProteinLow, new LocalText("Eat about {0} g more protein a day.", Math.Max(5, RoundTo(minimum - protein, 5))),
                new LocalText("You average {0} g and your minimum is {1} g. Protein keeps the muscle you have and builds new.", Math.Round(protein, MidpointRounding.AwayFromZero), minimum));
        }

        if (x.Workouts < MinWorkoutsPerWeek * Weeks && x.WorkoutsLastWeek < MinWorkoutsPerWeek)
        {
            Add(RecommendationKind.TrainMoreOften, new LocalText("Train at least {0} times a week.", MinWorkoutsPerWeek),
                new LocalText("Workouts in the last 4 weeks: {0}. The World Health Organization recommends strength training on 2 or more days a week.", x.Workouts));
        }
        else if (x is { Workouts: >= MinWorkoutsPerWeek * Weeks, SetsPerWeek: { } sets }
            && LargeMuscles.Select(m => (Muscle: m, Sets: sets.GetValueOrDefault(m))).MinBy(m => m.Sets) is var least && least.Sets < MinSetsPerWeek)
        {
            // An enum's own name is the key of its translation (Localizer.Enum), and these are single words.
            Add(RecommendationKind.MuscleNeglected, new LocalText("{0}: do at least {1} sets a week.", new LocalText(least.Muscle.ToString()), MinSetsPerWeek),
                new LocalText("You average {0} sets a week over the last 4 weeks, counting half for exercises where it only helps.", One(Math.Floor(least.Sets * 10) / 10)));
        }

        if (x.Macros is { } targets)
        {
            // Too little of everything, eaten or logged, has too little fat and fiber in it as well: that is said above.
            var enough = !EatsTooLittle(x);
            if (enough && x.FatG is { } fat && fat < targets.FatMinG * (1 - NutrientTolerance))
            {
                Add(RecommendationKind.FatLow, new LocalText("Eat about {0} g more fat a day.", Math.Max(5, RoundTo(targets.FatMinG - fat, 5))),
                    new LocalText("You average {0} g and your minimum is {1} g. The body needs fat for its hormones and to take in some vitamins.", Whole(fat), targets.FatMinG));
            }

            if (enough && x.FiberG is { } fiber && fiber < targets.FiberMinG * (1 - NutrientTolerance))
            {
                Add(RecommendationKind.FiberLow, new LocalText("Eat more fiber: beans, whole grains, vegetables and fruit."),
                    new LocalText("You average {0} g and your minimum is {1} g. Fiber is good for the heart and keeps you full for longer.", Whole(fiber), targets.FiberMinG));
            }

            if (x.SaturatedFatG is { } saturated && saturated > targets.SaturatedFatMaxG * (1 + NutrientTolerance))
            {
                Add(RecommendationKind.SaturatedFatHigh, new LocalText("Eat less saturated fat: fatty meat, butter, cheese and sweets."),
                    new LocalText("You average {0} g and your maximum is {1} g. More than that raises cholesterol.", Whole(saturated), targets.SaturatedFatMaxG));
            }
        }

        return list;
    }

    /// <summary>
    /// The one shown on Today: the most important that asks for a change. What a cut's check-in there already says
    /// (<see cref="CutCheck"/>) isn't repeated, nor is it once the check-ins are dismissed. Fat and fiber stay in the
    /// analysis: Today has their meters, and most people would see nothing else here.
    /// </summary>
    /// <param name="checks">The check-ins on Today.</param>
    /// <param name="dismissed">The check-ins are dismissed for the week.</param>
    /// <param name="workouts">Today shows workouts; without them it says nothing about training either.</param>
    public static Recommendation? ForToday(IEnumerable<Recommendation> all, IReadOnlyCollection<CutCheckIn> checks, bool dismissed, bool workouts = true)
    {
        bool Said(CutCheckKind kind) => dismissed || checks.Any(c => c.Kind == kind);
        return all.FirstOrDefault(r => r.Kind switch
        {
            RecommendationKind.OnTrack or RecommendationKind.FatLow or RecommendationKind.FiberLow or RecommendationKind.SaturatedFatHigh => false,
            RecommendationKind.LosingTooFast => !Said(CutCheckKind.TooFast),
            RecommendationKind.ProteinLow => !Said(CutCheckKind.ProteinLow),
            RecommendationKind.TrainMoreOften or RecommendationKind.MuscleNeglected => workouts,
            _ => true,
        });
    }

    /// <summary>How many of these days there are without a gap up to and including yesterday.</summary>
    public static int DaysInARow(IEnumerable<DateOnly> days, DateOnly today)
    {
        var known = days.ToHashSet();
        var count = 0;
        while (known.Contains(today.AddDays(-1 - count)))
        {
            count++;
        }

        return count;
    }

    private static bool EatsTooLittle(RecommendationInput x) => x.Kcal < x.MinKcal * (1 - TargetTolerance);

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

        // Nobody gains on less than the minimum: what is logged can't be all of it, and it is no amount to go down from.
        LocalText EatLess() => x.Kcal < x.MinKcal ? CheckTheLog() : new LocalText("Eat about {0} kcal less a day.", kcal);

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
                    overTarget > 0 ? new LocalText("Eat to your target: about {0} kcal less a day.", RoundTo(overTarget, 10)) : CheckTheLog(),
                    pace);

            case Goal.Bulk when change > FastGainPercentPerWeek && change > FastTimesTarget * x.TargetRatePercent:
                return new Recommendation(RecommendationKind.GainingTooFast, EatLess(),
                    new LocalText("Your weight changes by {0}% a week, and the plan is {1}%. Over 0.5% a week most of the gain is fat.", Signed(change), Signed(planned)));

            case Goal.Bulk when change < SlowTimesTarget * x.TargetRatePercent:
                return new Recommendation(RecommendationKind.GainingTooSlowly,
                    overTarget < 0 ? new LocalText("Eat to your target: about {0} kcal more a day.", RoundTo(-overTarget, 10)) : new LocalText("Eat about {0} kcal more a day.", kcal),
                    pace);

            case Goal.Maintain when Math.Abs(change) > SteadyPercentPerWeek:
                return new Recommendation(RecommendationKind.NotSteady,
                    change > 0 ? EatLess() : new LocalText("Eat about {0} kcal more a day.", kcal),
                    new LocalText("Your goal is to maintain, and your weight changes by {0}% a week. Up to {1}% is normal.", Signed(change), SteadyPercentPerWeek.ToString(CultureInfo.InvariantCulture)));

            case Goal.Maintain:
                return new Recommendation(RecommendationKind.OnTrack, new LocalText("Keep going as you are."),
                    new LocalText("Your weight is steady: {0}% a week.", Signed(change)));

            default:
                return new Recommendation(RecommendationKind.OnTrack, new LocalText("Keep going as you are."), pace);
        }
    }

    private static LocalText CheckTheLog() => new LocalText("Check what isn't logged: oil, drinks, bites between meals.");

    private static decimal Whole(decimal value) => Math.Round(value, MidpointRounding.AwayFromZero);

    private static string One(decimal value) => Math.Round(value, 1, MidpointRounding.AwayFromZero).ToString("0.#", CultureInfo.InvariantCulture);

    private static string Signed(decimal percent) =>
        Math.Round(percent, 2, MidpointRounding.AwayFromZero).ToString("+0.##;−0.##;0", CultureInfo.InvariantCulture);

    private static int RoundTo(decimal value, int step) => (int)Math.Round(value / step, MidpointRounding.AwayFromZero) * step;
}
