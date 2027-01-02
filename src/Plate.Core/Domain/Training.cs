namespace Plate.Core.Domain;

public enum DumbbellLoad { Total, PerHand }

public class Exercise
{
    public int Id { get; set; }
    public string Name { get; set; } = "";
    public Muscle PrimaryMuscle { get; set; }
    public List<Muscle> SecondaryMuscles { get; set; } = [];
    public Equipment Equipment { get; set; }

    /// <summary>Its sets are held for a time (a plank) instead of counted in repetitions.</summary>
    public bool IsTimed { get; set; }

    public decimal? BodyweightShare { get; set; }
    public bool IsAssisted { get; set; }
    public bool IsUnilateral { get; set; }
    public DumbbellLoad DumbbellLoad { get; set; }


    /// <summary>Null for the shared seed library; set for a user's custom exercise.</summary>
    public string? OwnerUserId { get; set; }

    public bool IsArchived { get; set; }
}

public class WorkoutTemplate
{
    public const int MaxNameLength = 100;

    public int Id { get; set; }
    public string UserId { get; set; } = "";
    public string Name { get; set; } = "";
    public int SortOrder { get; set; }
    public bool IsArchived { get; set; }
    public List<TemplateExercise> Exercises { get; set; } = [];
}

public interface ISupersetItem
{
    int Id { get; }
    int SortOrder { get; set; }
    int? SupersetGroup { get; set; }
}

public class TemplateExercise : ISupersetItem
{
    public const int DefaultWorkingSets = 3;
    public const int DefaultRestSeconds = 120;
    public const int DefaultRepMin = 8;
    public const int DefaultRepMax = 12;

    public int Id { get; set; }
    public int TemplateId { get; set; }
    public WorkoutTemplate Template { get; set; } = null!;
    public int ExerciseId { get; set; }
    public Exercise Exercise { get; set; } = null!;
    public int SortOrder { get; set; }

    /// <summary>Null falls back to the profile's default working sets.</summary>
    public int? WorkingSets { get; set; }

    public int RepMin { get; set; } = DefaultRepMin;
    public int RepMax { get; set; } = DefaultRepMax;

    /// <summary>Null falls back to the profile's default rest.</summary>
    public int? RestSeconds { get; set; }

    /// <summary>Contiguous exercises in a template sharing a non-null group id form one superset (SPEC section 7).</summary>
    public int? SupersetGroup { get; set; }

    /// <summary>Set when deleted; the row is hidden and can be restored for a while (undo), then purged.</summary>
    public DateTimeOffset? DeletedAt { get; set; }
}

public class WorkoutSession
{
    public int Id { get; set; }
    public string UserId { get; set; } = "";

    /// <summary>Null for a freestyle session.</summary>
    public int? TemplateId { get; set; }
    public WorkoutTemplate? Template { get; set; }

    public DateTimeOffset StartedAt { get; set; }
    public DateTimeOffset? EndedAt { get; set; }
    public string? Notes { get; set; }
    public List<SessionExercise> Exercises { get; set; } = [];

    public bool IsActive => EndedAt is null;
}

/// <summary>
/// An exercise within a session. Rep range, set count and rest are copied from the template at session start, and the
/// weight increase from the exercise's settings (else the profile), so later edits don't rewrite history.
/// </summary>
public class SessionExercise : ISupersetItem
{
    public int Id { get; set; }
    public int SessionId { get; set; }
    public WorkoutSession Session { get; set; } = null!;
    public int ExerciseId { get; set; }
    public Exercise Exercise { get; set; } = null!;
    public int SortOrder { get; set; }
    public int RepMin { get; set; }
    public int RepMax { get; set; }
    /// <summary>The planned working sets: copied from the template, then grown or shrunk as rows are added or removed.</summary>
    public int WorkingSets { get; set; }

    /// <summary>Warm-up rows added in this session; a blank one shows for each beyond the warm-ups logged.</summary>
    public int WarmupSlots { get; set; }

    /// <summary>The rungs of the warm-up ramp whose rows were removed, a bit each, so a reload leaves out the same ones.</summary>
    public int WarmupRungsRemoved { get; set; }

    public decimal WeightIncrementKg { get; set; }

    /// <summary>Copied from the exercise too, so a workout keeps what its sets were counted in.</summary>
    public bool IsTimed { get; set; }

    public decimal? BodyweightShare { get; set; }
    public bool IsAssisted { get; set; }
    public bool IsUnilateral { get; set; }
    public DumbbellLoad DumbbellLoad { get; set; }


    public decimal? BodyweightKg { get; set; }
    public int RestSeconds { get; set; } = TemplateExercise.DefaultRestSeconds;

    /// <summary>Contiguous exercises in a session sharing a non-null group id form one superset (SPEC section 7).</summary>
    public int? SupersetGroup { get; set; }

    public List<SetEntry> Sets { get; set; } = [];

    /// <summary>Set when deleted; the row is hidden and can be restored for a while (undo), then purged.</summary>
    public DateTimeOffset? DeletedAt { get; set; }
}

public class SetEntry
{
    public int Id { get; set; }
    public int SessionExerciseId { get; set; }
    public SessionExercise SessionExercise { get; set; } = null!;
    public int SetNumber { get; set; }
    public decimal WeightKg { get; set; }
    /// <summary>0 in a timed set.</summary>
    public int Reps { get; set; }
    public int? RepsRight { get; set; }

    /// <summary>How long a timed set was held; null for a set counted in repetitions.</summary>
    public int? Seconds { get; set; }

    /// <summary>What the row's second field holds: seconds in a timed set, else repetitions.</summary>
    public int Amount => Seconds ?? Reps;

    /// <summary>5 to 10 in 0.5 steps, or null.</summary>
    public decimal? Rpe { get; set; }

    public bool IsWarmup { get; set; }
    public DateTimeOffset CompletedAt { get; set; }

    /// <summary>Generated by the client so a retried request doesn't create a duplicate.</summary>
    public Guid ClientId { get; set; }

    /// <summary>Set when deleted; the row is hidden and can be restored for a while (undo), then purged.</summary>
    public DateTimeOffset? DeletedAt { get; set; }
}

/// <summary>One user's note, bar weight and weight increase for an exercise. Exercises are shared seed rows, so these live apart.</summary>
public class UserExerciseSettings
{
    public const int MaxNoteLength = 200;

    public string UserId { get; set; } = "";
    public int ExerciseId { get; set; }
    public string? Note { get; set; }

    /// <summary>Null uses the profile's bar for barbell exercises; any value turns the plate calculator on.</summary>
    public decimal? BarWeightKg { get; set; }

    /// <summary>What progression adds once every set reaches the top of the range; null uses the profile's default.</summary>
    public decimal? WeightIncrementKg { get; set; }
    public DumbbellLoad? DumbbellLoad { get; set; }

    /// <summary>Done one arm or leg at a time, or with both; null as the exercise itself says.</summary>
    public bool? OneSided { get; set; }
}
