namespace Plate.Core.Domain;

/// <summary>The muscle groups an exercise can train.</summary>
public enum Muscle
{
    Chest,
    Back,
    Shoulders,
    Biceps,
    Triceps,
    Forearms,
    Quads,
    Hamstrings,
    Glutes,
    Calves,
    Abs,
}

/// <summary>What an exercise is done with. A barbell turns the plate calculator on, and bodyweight changes the progression.</summary>
public enum Equipment
{
    Barbell,
    Dumbbell,
    Machine,
    Cable,
    Bodyweight,
    Other,
}

/// <summary>The kind of an exercise (SPEC 14.12). It decides what a set records, weight and reps or time, and how its calories are calculated.</summary>
public enum ExerciseCategory
{
    Strength,
    Cardio,
    Stretching,
}

/// <summary>Sex, for the energy equations and the lowest calorie target.</summary>
public enum Sex
{
    Male,
    Female,
}

/// <summary>NASEM 2023 physical activity categories (SPEC 5.5). The order matters: each is more active than the last.</summary>
public enum ActivityLevel
{
    Inactive,
    LowActive,
    Active,
    VeryActive,
}

/// <summary>What the calorie target is for: losing weight, keeping it or gaining it.</summary>
public enum Goal
{
    Cut,
    Maintain,
    Bulk,
}

/// <summary>The app's colours; System follows the device.</summary>
public enum Theme
{
    Dark,
    Light,
    System,
}

/// <summary>The languages the app is translated to.</summary>
public enum Language
{
    English,
    Bulgarian,
}
