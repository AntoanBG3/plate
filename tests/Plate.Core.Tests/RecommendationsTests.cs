using FluentAssertions;
using Plate.Core.Analysis;
using Plate.Core.Analytics;
using Plate.Core.Domain;
using Plate.Core.Nutrition;

namespace Plate.Core.Tests;

/// <summary>The recommendations by rule (SPEC 5.13): when each one is given and with what figures.</summary>
public class RecommendationsTests
{
    private static readonly DateOnly Today = new(2027, 4, 1);

    /// <summary>A line at 80 kg today that changes by this many % of it a week.</summary>
    private static TrendLine Changing(decimal percentPerWeek)
    {
        var slope = 80m * percentPerWeek / 100m / 7m;
        return new TrendLine(Today, 80m - slope, slope, 0.9m, 29);
    }

    /// <summary>Someone who logs, trains and is in the normal range, so that only the rule under test can speak.</summary>
    private static RecommendationInput Person(Goal goal, decimal rate, decimal changePercent) => new(goal, rate, Today,
        PlanDays: 60, Bmi: 23, Line: Changing(changePercent), WeighIns: 28, LoggedDays: 7,
        Kcal: 2500, TargetKcal: 2500, ProteinG: 150, ProteinMinG: 130, Workouts: 12);

    private static RecommendationKind[] Kinds(RecommendationInput input) => Recommendations.For(input).Select(r => r.Kind).ToArray();

    [Theory]
    [InlineData(Goal.Cut, 0.5, -0.5)]
    [InlineData(Goal.Cut, 0.5, -0.25)] // exactly half the plan is still in time
    [InlineData(Goal.Cut, 0.5, -1.0)] // 1% is the limit, not over it
    [InlineData(Goal.Cut, 1.0, -1.4)] // over 1%, but under one and a half times the plan
    [InlineData(Goal.Bulk, 0.25, 0.25)]
    [InlineData(Goal.Bulk, 0.25, 0.5)]
    [InlineData(Goal.Maintain, 0, 0.25)]
    [InlineData(Goal.Maintain, 0, -0.25)]
    public void With_the_weight_changing_as_planned_there_is_nothing_to_change(Goal goal, double rate, double change) =>
        Kinds(Person(goal, (decimal)rate, (decimal)change)).Should().Equal(RecommendationKind.OnTrack);

    [Fact]
    public void Losing_too_fast_says_how_much_more_to_eat()
    {
        // Planned -0.5%, real -1.5%: 1% of 80 kg is 0.8 kg a week, × 7700 / 7 = 880 kcal a day, to the nearest 50.
        var r = Recommendations.For(Person(Goal.Cut, 0.5m, -1.5m)).Should().ContainSingle().Subject;

        r.Kind.Should().Be(RecommendationKind.LosingTooFast);
        r.Advice.ToString().Should().Be("Eat about 900 kcal more a day.");
        r.Reason.ToString().Should().Be("Your weight changes by −1.5% a week, and the plan is −0.5%. Losing over 1% a week costs muscle too.");
    }

    [Fact]
    public void Losing_too_slowly_looks_at_what_was_eaten_first()
    {
        var logged = Recommendations.For(Person(Goal.Cut, 0.5m, 0.1m)).Single();
        logged.Kind.Should().Be(RecommendationKind.LosingTooSlowly);
        logged.Advice.ToString().Should().Be("Check what isn't logged: oil, drinks, bites between meals.");
        logged.Reason.ToString().Should().Be("Your weight changes by +0.1% a week, and the plan is −0.5%.");

        var over = Recommendations.For(Person(Goal.Cut, 0.5m, -0.2m) with { Kcal = 2784 }).Single();
        over.Advice.ToString().Should().Be("Eat to your target: about 280 kcal less a day.");
    }

    [Fact]
    public void A_new_cut_is_not_judged_by_the_weeks_before_it_and_a_diet_break_not_at_all()
    {
        Kinds(Person(Goal.Cut, 0.5m, -1.5m) with { PlanDays = 13 }).Should().BeEmpty();
        Kinds(Person(Goal.Cut, 0.5m, -1.5m) with { PlanDays = 14 }).Should().Equal(RecommendationKind.LosingTooFast);
        Kinds(Person(Goal.Cut, 0.5m, 0) with { PlanDays = 27 }).Should().BeEmpty();
        Kinds(Person(Goal.Cut, 0.5m, 0) with { PlanDays = 28 }).Should().Equal(RecommendationKind.LosingTooSlowly);
        Kinds(Person(Goal.Cut, 0.5m, 0) with { OnDietBreak = true }).Should().BeEmpty();
    }

    [Theory]
    [InlineData(Goal.Maintain, 0, -0.5, RecommendationKind.NotSteady)] // still losing from the cut before it
    [InlineData(Goal.Bulk, 0.25, -0.5, RecommendationKind.GainingTooSlowly)]
    [InlineData(Goal.Bulk, 0.25, 0.75, RecommendationKind.GainingTooFast)]
    [InlineData(Goal.Cut, 1.0, -0.25, RecommendationKind.LosingTooSlowly)] // a cut that was made faster
    [InlineData(Goal.Cut, 0.5, -0.7, RecommendationKind.OnTrack)] // nor praised for them
    [InlineData(Goal.Maintain, 0, -0.2, RecommendationKind.OnTrack)]
    public void A_new_goal_or_pace_is_not_judged_by_the_weeks_before_it(Goal goal, double rate, double change, RecommendationKind later)
    {
        var person = Person(goal, (decimal)rate, (decimal)change);
        Kinds(person with { PlanDays = 27 }).Should().BeEmpty();
        Kinds(person with { PlanDays = 28 }).Should().Equal(later);
        Kinds(person with { PlanDays = null }).Should().Equal([later], "the goal has never changed");
    }

    [Fact]
    public void Averages_over_too_few_days_give_no_advice()
    {
        // 4 days: the averages are called unreliable, so neither the protein nor the calories are judged by them.
        var few = Person(Goal.Cut, 0.5m, 0) with { LoggedDays = 4, ProteinG = 80, Kcal = 2800 };
        var list = Recommendations.For(few);
        list.Select(r => r.Kind).Should().Equal(RecommendationKind.LogMoreDays, RecommendationKind.LosingTooSlowly);
        list[1].Advice.ToString().Should().StartWith("Check what isn't logged");

        Kinds(few with { LoggedDays = 5 }).Should().Equal(RecommendationKind.LosingTooSlowly, RecommendationKind.ProteinLow);
        Recommendations.For(few with { LoggedDays = 5 })[0].Advice.ToString().Should().Be("Eat to your target: about 300 kcal less a day.");
    }

    [Fact]
    public void Gaining_too_fast_or_too_slowly()
    {
        // Planned +0.25%, real +0.75%: 0.5% of 80 kg is 0.4 kg a week, × 7700 / 7 = 440 kcal a day.
        var fast = Recommendations.For(Person(Goal.Bulk, 0.25m, 0.75m)).Single();
        (fast.Kind, fast.Advice.ToString()).Should().Be((RecommendationKind.GainingTooFast, "Eat about 450 kcal less a day."));

        // 0.25% of 80 kg = 0.2 kg a week = 220 kcal a day, unless the target itself isn't eaten.
        var slow = Recommendations.For(Person(Goal.Bulk, 0.25m, 0)).Single();
        (slow.Kind, slow.Advice.ToString()).Should().Be((RecommendationKind.GainingTooSlowly, "Eat about 200 kcal more a day."));
        Recommendations.For(Person(Goal.Bulk, 0.25m, 0) with { Kcal = 2200 }).Single().Advice.ToString().Should().Be("Eat to your target: about 300 kcal more a day.");
    }

    [Fact]
    public void While_maintaining_a_drift_is_turned_back()
    {
        // 0.5% of 80 kg = 0.4 kg a week = 440 kcal a day.
        Recommendations.For(Person(Goal.Maintain, 0, 0.5m)).Single().Advice.ToString().Should().Be("Eat about 450 kcal less a day.");
        var losing = Recommendations.For(Person(Goal.Maintain, 0, -0.5m)).Single();
        (losing.Kind, losing.Advice.ToString()).Should().Be((RecommendationKind.NotSteady, "Eat about 450 kcal more a day."));
    }

    [Fact]
    public void A_reached_goal_comes_before_the_pace()
    {
        Kinds(Person(Goal.Cut, 0.5m, -1.5m) with { GoalKg = 80 }).Should().Equal(RecommendationKind.GoalReached);
        Kinds(Person(Goal.Bulk, 0.25m, 0.75m) with { GoalKg = 79 }).Should().Equal(RecommendationKind.GoalReached);
        Kinds(Person(Goal.Cut, 0.5m, -0.5m) with { GoalKg = 79.9m }).Should().Equal(RecommendationKind.OnTrack);
        Kinds(Person(Goal.Maintain, 0, 0) with { GoalKg = 90 }).Should().Equal(RecommendationKind.OnTrack);
    }

    [Theory]
    [InlineData(Goal.Cut, 18.4, true)]
    [InlineData(Goal.Maintain, 18.4, true)]
    [InlineData(Goal.Bulk, 18.4, false)]
    [InlineData(Goal.Cut, 18.5, false)]
    public void An_underweight_person_is_told_to_gain(Goal goal, double bmi, bool told) =>
        Kinds(Person(goal, 0.5m, goal == Goal.Cut ? -0.5m : goal == Goal.Bulk ? 0.5m : 0) with { Bmi = (decimal)bmi })
            .Contains(RecommendationKind.Underweight).Should().Be(told);

    [Theory]
    [InlineData(Goal.Bulk, 30, true)]
    [InlineData(Goal.Bulk, 29.9, false)]
    [InlineData(Goal.Cut, 35, false)]
    public void A_bulk_is_not_for_an_obese_person(Goal goal, double bmi, bool told) =>
        Kinds(Person(goal, 0.5m, goal == Goal.Cut ? -0.5m : 0.5m) with { Bmi = (decimal)bmi }).Contains(RecommendationKind.ObesityOnBulk).Should().Be(told);

    [Theory]
    [InlineData(Goal.Cut, 18.4, -0.5, RecommendationKind.Underweight)] // on plan: not "keep going" too
    [InlineData(Goal.Cut, 18.4, 0, RecommendationKind.Underweight)] // slower than planned: not "eat less" too
    [InlineData(Goal.Maintain, 18.4, 0, RecommendationKind.Underweight)]
    [InlineData(Goal.Bulk, 30, 0, RecommendationKind.ObesityOnBulk)] // slower than planned: not "eat more" too
    public void A_goal_that_is_wrong_for_the_weight_gets_no_advice_on_how_to_follow_it(Goal goal, double bmi, double change, RecommendationKind only) =>
        Kinds(Person(goal, 0.5m, (decimal)change) with { Bmi = (decimal)bmi }).Should().Equal(only);

    [Fact]
    public void Protein_under_the_minimum_and_too_few_workouts_are_named_with_their_figures()
    {
        var list = Recommendations.For(Person(Goal.Bulk, 0.25m, 0.25m) with { ProteinG = 107.6m, Workouts = 7 });

        list.Select(r => r.Kind).Should().Equal(RecommendationKind.OnTrack, RecommendationKind.ProteinLow, RecommendationKind.TrainMoreOften);
        list[1].Advice.ToString().Should().Be("Eat about 20 g more protein a day.");
        list[1].Reason.ToString().Should().StartWith("You average 108 g and your minimum is 130 g.");
        list[2].Reason.ToString().Should().StartWith("Workouts in the last 4 weeks: 7.");
        Kinds(Person(Goal.Bulk, 0.25m, 0.25m) with { ProteinG = 129.5m, Workouts = 8 }).Should().Equal([RecommendationKind.OnTrack], "129.5 g is shown as 130 g");
        Kinds(Person(Goal.Bulk, 0.25m, 0.25m) with { ProteinG = 124.5m, ProteinMinG = 125, Workouts = 8 }).Should().Equal([RecommendationKind.OnTrack], "and 124.5 g as 125 g");
    }

    [Fact]
    public void A_new_account_is_told_what_to_record_and_nothing_about_its_weight()
    {
        var list = Recommendations.For(new RecommendationInput(Goal.Cut, 0.5m, Today, PlanDays: 0));

        list.Select(r => r.Kind).Should().Equal(RecommendationKind.WeighMoreOften, RecommendationKind.LogMoreDays, RecommendationKind.TrainMoreOften);
        list.Should().OnlyContain(r => r.Reason.ToString().Contains('0'));
    }

    /// <summary>The targets of a man of 80 kg and 180 cm eating 2500 kcal: fat from 55 g, fiber from 35 g and saturated fat to 28 g.</summary>
    private static readonly MacroTarget Macros = MacroTargets.Calculate(2500, new UserProfile { HeightCm = 180, BirthYear = 1996 }, 80m, Today)!;

    [Theory]
    [InlineData(8, 4, 0, false)] // enough of them, though over 13 days there is no line yet: only time is missing
    [InlineData(3, 3, 0, false)] // began this week and already does what the advice asks for
    [InlineData(6, 2, 0, true)]
    [InlineData(7, 0, 7, false)] // once a week
    [InlineData(7, 0, 8, true)]
    public void Weighing_more_often_is_said_only_to_someone_who_does_not(int weighIns, int lastWeek, int daysSince, bool told)
    {
        var person = Person(Goal.Cut, 0.5m, -0.5m) with { Line = null, WeighIns = weighIns, WeighInsLastWeek = lastWeek, DaysSinceWeighIn = daysSince };
        Kinds(person).Contains(RecommendationKind.WeighMoreOften).Should().Be(told);
    }

    [Fact]
    public void A_line_that_ended_over_a_week_ago_says_nothing_about_the_pace()
    {
        var list = Recommendations.For(Person(Goal.Cut, 0.5m, -1.5m) with { DaysSinceWeighIn = 12 });

        list.Should().ContainSingle().Which.Kind.Should().Be(RecommendationKind.WeighMoreOften);
        list[0].Advice.ToString().Should().Be("Weigh yourself at least 3 times a week, in the morning.");
        list[0].Reason.ToString().Should().StartWith("Days since your last weigh-in: 12.");
        Kinds(Person(Goal.Cut, 0.5m, -1.5m) with { DaysSinceWeighIn = 7 }).Should().Equal(RecommendationKind.LosingTooFast);
    }

    [Fact]
    public void Someone_who_has_just_begun_to_log_and_train_is_not_told_to()
    {
        var person = Person(Goal.Maintain, 0, 0) with { LoggedDays = 3, LoggedInARow = 3, ProteinG = 50, Workouts = 2, WorkoutsLastWeek = 2 };
        Kinds(person).Should().Equal([RecommendationKind.OnTrack], "and three days are still too few to judge the protein by");

        Kinds(person with { LoggedInARow = 2 }).Should().Contain(RecommendationKind.LogMoreDays);
        Kinds(person with { WorkoutsLastWeek = 1 }).Should().Contain(RecommendationKind.TrainMoreOften);
    }

    [Fact]
    public void Days_in_a_row_are_counted_back_from_yesterday()
    {
        int Row(params int[] daysAgo) => Recommendations.DaysInARow(daysAgo.Select(d => Today.AddDays(-d)), Today);

        Row(1, 2, 3, 5).Should().Be(3);
        Row(0, 2, 3).Should().Be(0, "nothing was logged yesterday");
        Row().Should().Be(0);
    }

    [Theory]
    [InlineData(Goal.Cut, 59.7, true)] // 180 cm: 59.7 kg is 18.4
    [InlineData(Goal.Cut, 59.9, false)] // and what the advice names is 18.5
    [InlineData(Goal.Bulk, 59.7, false)]
    public void A_goal_weight_that_would_be_underweight_is_named(Goal goal, double goalKg, bool told)
    {
        var list = Recommendations.For(Person(goal, 0.5m, goal == Goal.Cut ? -0.5m : 0.5m) with { GoalKg = (decimal)goalKg, AdultHeightCm = 180 });

        list.Any(r => r.Kind == RecommendationKind.GoalWeightTooLow).Should().Be(told);
        if (told)
        {
            list.Should().ContainSingle("it isn't told to keep going as well");
            list[0].Advice.ToString().Should().Be("Choose a goal weight of at least 59.9 kg.");
            list[0].Reason.ToString().Should().Be("At 59.7 kg your BMI would be 18.4. Under 18.5 is underweight.");
        }
    }

    [Fact]
    public void An_underweight_person_is_told_about_the_goal_itself_and_not_the_goal_weight() =>
        Kinds(Person(Goal.Cut, 0.5m, -0.5m) with { Bmi = 18.4m, GoalKg = 55, AdultHeightCm = 180 }).Should().Equal(RecommendationKind.Underweight);

    [Fact]
    public void Eating_under_the_minimum_is_not_called_on_track()
    {
        var person = Person(Goal.Cut, 0.5m, -0.5m) with { Kcal = 1420, TargetKcal = 1500, MinKcal = 1500 };
        var r = Recommendations.For(person).Should().ContainSingle().Subject;
        (r.Kind, r.Advice.ToString()).Should().Be((RecommendationKind.EatingTooLittle, "Eat at least 1500 kcal a day."));
        r.Reason.ToString().Should().StartWith("You average 1420 kcal.");

        Kinds(person with { Kcal = 1425 }).Should().Equal([RecommendationKind.OnTrack], "within 5% counts as eating it");
        Kinds(person with { LoggedDays = 4, LoggedInARow = 3 }).Should().Equal([RecommendationKind.OnTrack], "four days are too few to tell");
        Kinds(person with { Line = Changing(-1.5m) }).Should().Equal([RecommendationKind.LosingTooFast], "which already says to eat more");
        Kinds(person with { Line = Changing(0) }).Should().Equal([RecommendationKind.LosingTooSlowly], "which already says to look for what isn't logged");
        Kinds(person with { Bmi = 18m }).Should().Equal(RecommendationKind.Underweight, RecommendationKind.EatingTooLittle);
        // Choosing Maintain or a slower rate says nothing about the food.
        Kinds(person with { GoalKg = 80 }).Should().Equal(RecommendationKind.EatingTooLittle, RecommendationKind.GoalReached);
        Kinds(AtTheMinimum(1750, -0.28m) with { Kcal = 1100, MinKcal = 1500 }).Should().Equal(RecommendationKind.EatingTooLittle, RecommendationKind.TargetRaised);
        Recommendations.For(person with { Kcal = 1400.5m })[0].Reason.ToString().Should().StartWith("You average 1401 kcal.", "as the This week card rounds it");
    }

    [Theory]
    [InlineData(Goal.Maintain, 0, 0.5)]
    [InlineData(Goal.Bulk, 0.25, 0.75)]
    public void Someone_who_gains_on_less_than_the_minimum_is_not_told_to_eat_even_less(Goal goal, double rate, double change) =>
        Recommendations.For(Person(goal, (decimal)rate, (decimal)change) with { Kcal = 1499, MinKcal = 1500 }).Single().Advice.ToString().Should().StartWith("Check what isn't logged");

    [Fact]
    public void Fat_fiber_and_saturated_fat_are_compared_with_their_targets()
    {
        var person = Person(Goal.Maintain, 0, 0) with { Macros = Macros, FatG = 49.5m, FiberG = 31.5m, SaturatedFatG = 30.8m };
        Kinds(person).Should().Equal([RecommendationKind.OnTrack], "within 10% they are as good as on the limit");

        var list = Recommendations.For(person with { FatG = 40, FiberG = 18, SaturatedFatG = 41 });
        list.Select(r => r.Kind).Should().Equal(RecommendationKind.OnTrack, RecommendationKind.FatLow, RecommendationKind.FiberLow, RecommendationKind.SaturatedFatHigh);
        list[1].Advice.ToString().Should().Be("Eat about 15 g more fat a day.");
        list.Skip(1).Select(r => r.Reason.ToString()).Should().SatisfyRespectively(
            fat => fat.Should().StartWith("You average 40 g and your minimum is 55 g."),
            fiber => fiber.Should().StartWith("You average 18 g and your minimum is 35 g."),
            saturated => saturated.Should().StartWith("You average 41 g and your maximum is 28 g."));
        Kinds(person with { FatG = 49.4m, FiberG = 31.4m, SaturatedFatG = 30.9m }).Should().Equal(RecommendationKind.OnTrack, RecommendationKind.FatLow, RecommendationKind.FiberLow, RecommendationKind.SaturatedFatHigh);
        Kinds(person with { FatG = 20, FiberG = 8, Kcal = 1000, MinKcal = 1800 }).Should().Equal([RecommendationKind.EatingTooLittle], "too little of everything");
        Kinds(person with { FatG = 40, FiberG = 18, SaturatedFatG = 41, LoggedDays = 4, LoggedInARow = 4 }).Should().Equal(RecommendationKind.OnTrack);
    }

    [Fact]
    public void The_large_muscle_trained_least_is_named()
    {
        var sets = Recommendations.LargeMuscles.ToDictionary(m => m, _ => 4m);
        var person = Person(Goal.Maintain, 0, 0) with { Workouts = 8, SetsPerWeek = sets };
        Kinds(person).Should().Equal([RecommendationKind.OnTrack], "calves, arms and abs don't have to be trained on their own");

        var legs = person with { SetsPerWeek = new Dictionary<Muscle, decimal>(sets) { [Muscle.Hamstrings] = 1.25m, [Muscle.Glutes] = 3.99m } };
        var r = Recommendations.For(legs)[1];
        (r.Kind, r.Advice.ToString()).Should().Be((RecommendationKind.MuscleNeglected, "Hamstrings: do at least 4 sets a week."));
        r.Reason.ToString().Should().StartWith("You average 1.2 sets a week");
        Recommendations.For(person with { SetsPerWeek = new Dictionary<Muscle, decimal>(sets) { [Muscle.Glutes] = 3.99m } })[1].Reason.ToString()
            .Should().StartWith("You average 3.9 sets a week", "4 would contradict the advice");

        Kinds(legs with { Workouts = 7 }).Should().Equal([RecommendationKind.OnTrack, RecommendationKind.TrainMoreOften], "training more often comes first");
        Kinds(legs with { Workouts = 7, WorkoutsLastWeek = 2 }).Should().Equal([RecommendationKind.OnTrack], "too few workouts to tell");
    }

    [Fact]
    public void Sets_a_week_are_averaged_over_the_weeks_of_training()
    {
        VolumeSet Set(int daysAgo, bool warmup = false) => new(Today.AddDays(-daysAgo), Muscle.Chest, [Muscle.Triceps], warmup);

        WeeklyVolume.PerWeek([Set(27), Set(20), Set(13), Set(0), Set(28), Set(1, warmup: true)], Today, 4)
            .Should().BeEquivalentTo(new Dictionary<Muscle, decimal> { [Muscle.Chest] = 1m, [Muscle.Triceps] = 0.5m });
        WeeklyVolume.PerWeek([.. Enumerable.Repeat(Set(13), 6), .. Enumerable.Repeat(Set(2), 6)], Today, 4)![Muscle.Chest].Should().Be(6m, "training began two weeks ago");
        // Exactly two or three weeks after the first workout, before today's: today isn't another week.
        WeeklyVolume.PerWeek([.. Enumerable.Repeat(Set(14), 6), .. Enumerable.Repeat(Set(7), 6)], Today, 4)![Muscle.Chest].Should().Be(6m);
        WeeklyVolume.PerWeek([.. Enumerable.Repeat(Set(21), 6), .. Enumerable.Repeat(Set(14), 6), .. Enumerable.Repeat(Set(7), 6)], Today, 4)![Muscle.Chest].Should().Be(6m);
        WeeklyVolume.PerWeek([Set(0)], Today, 4)![Muscle.Chest].Should().Be(1m);
        WeeklyVolume.PerWeek([Set(28), Set(1, warmup: true)], Today, 4).Should().BeNull();
    }

    /// <summary>On a 0.8% cut whose target was raised to the 1500 kcal minimum and is eaten.</summary>
    private static RecommendationInput AtTheMinimum(int needKcal, decimal changePercent) =>
        Person(Goal.Cut, 0.8m, changePercent) with { Kcal = 1500, TargetKcal = 1500, NeedKcal = needKcal, FloorApplied = true };

    [Fact]
    public void A_cut_held_up_by_the_minimum_target_is_told_so_and_not_to_look_for_food_it_did_not_log()
    {
        // 250 kcal a day under the need are 0.23 kg a week, 0.28% of 80 kg.
        var r = Recommendations.For(AtTheMinimum(1750, -0.28m)).Should().ContainSingle().Subject;

        r.Kind.Should().Be(RecommendationKind.TargetRaised);
        r.Advice.ToString().Should().Be("Choose a slower rate, about 0.25% a week.");
        r.Reason.ToString().Should().Be("Your target was raised to the 1500 kcal minimum. With a daily need of 1750 kcal that is about −0.28% a week, and the plan is −0.8%.");

        Recommendations.For(AtTheMinimum(1450, 0)).Single().Advice.ToString().Should().Be("Choose Maintain: your target can't go any lower.");
    }

    [Fact]
    public void Under_the_minimum_target_too_a_cut_slower_than_the_target_allows_is_too_slow()
    {
        Recommendations.For(AtTheMinimum(1750, -0.1m) with { Kcal = 1800 }).Single().Advice.ToString().Should().Be("Eat to your target: about 300 kcal less a day.");
        Recommendations.For(AtTheMinimum(1900, 0)).Single().Advice.ToString().Should().Be("Check what isn't logged: oil, drinks, bites between meals.");
        Kinds(AtTheMinimum(1750, -0.1m)).Should().Equal([RecommendationKind.TargetRaised], "0.18% a week off is within what counts as steady");
        Kinds(AtTheMinimum(1750, -0.28m) with { FloorApplied = false }).Should().Equal(RecommendationKind.LosingTooSlowly);
    }

    [Fact]
    public void Today_shows_the_first_that_asks_for_a_change()
    {
        static RecommendationKind? First(RecommendationInput x, bool dismissed = false, params CutCheckKind[] checks) =>
            Recommendations.ForToday(Recommendations.For(x), checks.Select(c => new CutCheckIn(c)).ToList(), dismissed)?.Kind;

        First(Person(Goal.Cut, 0.5m, -0.5m)).Should().BeNull("keeping on is not a change");
        First(Person(Goal.Cut, 0.5m, -0.5m) with { Workouts = 2 }).Should().Be(RecommendationKind.TrainMoreOften, "the pace that is right comes first in the list");
        // Losing 2% a week with little protein: on a cut, Today's check-ins say both.
        var fast = Person(Goal.Cut, 0.5m, -2m) with { ProteinG = 100, Workouts = 2 };
        Kinds(fast).Should().Equal(RecommendationKind.LosingTooFast, RecommendationKind.ProteinLow, RecommendationKind.TrainMoreOften);
        First(fast, checks: [CutCheckKind.TooFast, CutCheckKind.ProteinLow]).Should().Be(RecommendationKind.TrainMoreOften);
        First(fast, dismissed: true).Should().Be(RecommendationKind.TrainMoreOften);
        // Their pace is that of the trend weight, which follows late: until they say it, the recommendation does.
        First(fast).Should().Be(RecommendationKind.LosingTooFast);
        First(fast, checks: CutCheckKind.TooFast).Should().Be(RecommendationKind.ProteinLow);
        First(Person(Goal.Cut, 0.5m, -0.5m) with { Macros = Macros, FatG = 20, FiberG = 5, SaturatedFatG = 60 }).Should().BeNull("Today has the meters for these");
        First(Person(Goal.Bulk, 0.25m, 0.25m) with { ProteinG = 100 }).Should().Be(RecommendationKind.ProteinLow, "there are no check-ins while bulking");
    }

    [Fact]
    public void Today_says_nothing_about_training_when_workouts_are_hidden_there()
    {
        var x = Person(Goal.Bulk, 0.25m, 0.25m) with { Workouts = 2 };
        RecommendationKind? First(RecommendationInput input) => Recommendations.ForToday(Recommendations.For(input), [], dismissed: false, workouts: false)?.Kind;

        Kinds(x).Should().Contain(RecommendationKind.TrainMoreOften, "the analysis still says it");
        First(x).Should().BeNull();
        First(x with { ProteinG = 100 }).Should().Be(RecommendationKind.ProteinLow);
        Recommendations.ForToday([new Recommendation(RecommendationKind.MuscleNeglected, new("a"), new("b"))], [], dismissed: false, workouts: false).Should().BeNull();
    }
}
