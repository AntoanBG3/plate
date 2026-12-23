namespace Plate.Core.Training;

/// <summary>An exercise of a starter plan, by its name in the shared library, and its plan.</summary>
public sealed record StarterExercise(
    string ExerciseName,
    int WorkingSets,
    int RepMin,
    int RepMax,
    int RestSeconds);

/// <summary>One workout of a starter plan.</summary>
public sealed record StarterTemplate(
    string Name,
    IReadOnlyList<StarterExercise> Exercises);

/// <summary>A ready plan for a number of days a week.</summary>
public sealed record StarterPlan(
    string Id,
    string Name,
    string Summary,
    int DaysPerWeek,
    IReadOnlyList<StarterTemplate> Templates);

/// <summary>
/// Built-in starter plans for accounts with no templates yet (SPEC 5.11).
/// Exercises are referenced by their shared library seed name.
/// </summary>
public static class StarterPlans
{
    public const string FullBody2Id = "full-body-2";
    public const string FullBody3Id = "full-body-3";
    public const string UpperLower4Id = "upper-lower-4";

    public const int SeniorRecommendedAge = 65;
    public const int SecondsPerSet = 45;

    public static IReadOnlyList<StarterPlan> All { get; } =
    [
        new(
            Id: FullBody2Id,
            Name: "Full body, 2 days",
            Summary: "Machines and dumbbells, gentle on the joints, two days a week.",
            DaysPerWeek: 2,
            Templates:
            [
                new("Full body A",
                [
                    new("Leg press", 3, 10, 15, 90),
                    new("Machine chest press", 3, 10, 15, 90),
                    new("Seated cable row", 3, 10, 15, 90),
                    new("Seated leg curl", 3, 10, 15, 90),
                    new("Machine shoulder press", 3, 10, 15, 90),
                    new("Lat pulldown", 3, 10, 15, 90),
                ]),
                new("Full body B",
                [
                    new("Goblet squat", 3, 10, 15, 90),
                    new("Dumbbell bench press", 3, 10, 15, 90),
                    new("Chest-supported row", 3, 10, 15, 90),
                    new("Dumbbell Romanian deadlift", 3, 10, 15, 90),
                    new("Seated dumbbell shoulder press", 3, 10, 15, 90),
                    new("Glute bridge", 3, 10, 15, 90),
                ]),
            ]),
        new(
            Id: FullBody3Id,
            Name: "Full body, 3 days",
            Summary: "Two alternating full-body workouts across three days a week.",
            DaysPerWeek: 3,
            Templates:
            [
                new("Full body A",
                [
                    new("Squat", 4, 8, 12, 120),
                    new("Bench press", 4, 8, 12, 120),
                    new("Barbell row", 3, 8, 12, 90),
                    new("Romanian deadlift", 3, 8, 12, 120),
                    new("Seated dumbbell shoulder press", 3, 8, 12, 90),
                    new("Lat pulldown", 3, 8, 12, 90),
                    new("Lateral raise", 2, 10, 15, 60),
                ]),
                new("Full body B",
                [
                    new("Leg press", 4, 8, 12, 120),
                    new("Incline dumbbell press", 4, 8, 12, 90),
                    new("Seated cable row", 4, 8, 12, 90),
                    new("Seated leg curl", 4, 8, 12, 90),
                    new("Hip thrust", 3, 8, 12, 120),
                    new("Overhead press", 3, 8, 12, 120),
                ]),
            ]),
        new(
            Id: UpperLower4Id,
            Name: "Upper / Lower, 4 days",
            Summary: "Two upper-body and two lower-body workouts a week.",
            DaysPerWeek: 4,
            Templates:
            [
                new("Upper A",
                [
                    new("Bench press", 4, 6, 10, 150),
                    new("Barbell row", 4, 6, 10, 120),
                    new("Seated dumbbell shoulder press", 3, 8, 12, 90),
                    new("Lat pulldown", 3, 10, 15, 90),
                    new("Cable fly", 3, 10, 15, 60),
                    new("Dumbbell curl", 2, 10, 15, 60),
                ]),
                new("Lower A",
                [
                    new("Squat", 4, 6, 10, 150),
                    new("Romanian deadlift", 4, 6, 10, 120),
                    new("Leg press", 3, 10, 15, 90),
                    new("Seated leg curl", 3, 10, 15, 90),
                    new("Standing calf raise", 3, 10, 15, 60),
                    new("Cable crunch", 2, 10, 15, 60),
                ]),
                new("Upper B",
                [
                    new("Incline dumbbell press", 4, 6, 10, 120),
                    new("Pull-up", 3, 6, 10, 120),
                    new("Overhead press", 3, 6, 10, 120),
                    new("Seated cable row", 4, 10, 15, 90),
                    new("Lateral raise", 3, 10, 15, 60),
                    new("Triceps pushdown", 2, 10, 15, 60),
                ]),
                new("Lower B",
                [
                    new("Hack squat", 3, 6, 10, 120),
                    new("Hip thrust", 4, 6, 10, 120),
                    new("Bulgarian split squat", 3, 10, 15, 90),
                    new("Lying leg curl", 3, 10, 15, 90),
                    new("Seated calf raise", 3, 10, 15, 60),
                    new("Hanging leg raise", 3, 10, 15, 60),
                ]),
            ]),
    ];

    /// <summary>The plan with this id, or null.</summary>
    public static StarterPlan? Find(string? id) =>
        string.IsNullOrWhiteSpace(id)
            ? null
            : All.FirstOrDefault(p => string.Equals(p.Id, id, StringComparison.Ordinal));

    /// <summary>Suggests the 2-day plan at age 65 and over, and the 3-day full-body plan otherwise.</summary>
    public static StarterPlan Recommend(int? birthYear, int currentYear)
    {
        var id = birthYear is { } year && currentYear - year >= SeniorRecommendedAge
            ? FullBody2Id
            : FullBody3Id;
        return Find(id)!;
    }

    /// <summary>Estimated session length in minutes: sum of sets * (rest + 45 s), rounded to the nearest minute.</summary>
    public static int EstimatedMinutes(StarterTemplate template)
    {
        var totalSeconds = template.Exercises.Sum(e => e.WorkingSets * (e.RestSeconds + SecondsPerSet));
        return (int)Math.Round(totalSeconds / 60.0, MidpointRounding.AwayFromZero);
    }

    /// <summary>The shortest and the longest workout of a plan, in minutes.</summary>
    public static (int MinMinutes, int MaxMinutes) EstimatedMinutesRange(StarterPlan plan)
    {
        var lengths = plan.Templates.Select(EstimatedMinutes).ToList();
        return (lengths.Min(), lengths.Max());
    }
}
