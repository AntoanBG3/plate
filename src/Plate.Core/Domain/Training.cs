namespace Plate.Core.Domain;

/// <summary>An exercise of the shared library, or one a user made.</summary>
public class Exercise
{
    public const int MaxDescriptionLength = 1000;
    public const int MaxVideoUrlLength = 300;

    public int Id { get; set; }
    public string Name { get; set; } = "";

    /// <summary>The Bulgarian name an administrator gave a shared exercise (SPEC 14.14). Null uses the app's translation of <see cref="Name"/>.</summary>
    public string? NameBg { get; set; }

    public Muscle PrimaryMuscle { get; set; }

    /// <summary>
    /// The other muscles it works, in the order of <see cref="Muscle"/>. They are kept as <see cref="MuscleRows"/>, which a
    /// query has to use instead.
    /// </summary>
    public IReadOnlyList<Muscle> SecondaryMuscles
    {
        get => MuscleRows.Select(m => m.Muscle).Order().ToList();
        set
        {
            // The rows that stay are not replaced: their key is the muscle itself.
            MuscleRows.RemoveAll(m => !value.Contains(m.Muscle));
            MuscleRows.AddRange(value.Except(MuscleRows.Select(m => m.Muscle)).Select(m => new ExerciseMuscle { Muscle = m }).ToList());
        }
    }

    public List<ExerciseMuscle> MuscleRows { get; } = [];
    public Equipment Equipment { get; set; }
    public ExerciseCategory Category { get; set; }

    /// <summary>How it is done. In English for the shared library, whose text is translated like its names; as typed for a user's own.</summary>
    public string? Description { get; set; }

    /// <summary>The same in Bulgarian, as an administrator wrote it. Null uses the app's translation of <see cref="Description"/>.</summary>
    public string? DescriptionBg { get; set; }

    /// <summary>A video that shows it, or null.</summary>
    public string? VideoUrl { get; set; }

    /// <summary>How hard a cardio exercise is, in MET (SPEC 14.8). Null for the others, whose category has one value.</summary>
    public decimal? Met { get; set; }

    /// <summary>Null for the shared seed library; set for a user's custom exercise.</summary>
    public string? OwnerUserId { get; set; }

    /// <summary>
    /// The name a shared exercise has in the app's own library, which stays when an administrator renames it: the starter
    /// plans and the seed find it by this one. Null for exercises that aren't from the library.
    /// </summary>
    public string? SeedName { get; set; }

    /// <summary>When an administrator last changed a shared exercise. From then on a start of the app fills nothing in.</summary>
    public DateTimeOffset? EditedAt { get; set; }

    public bool IsArchived { get; set; }
}

/// <summary>One of the secondary muscles of an exercise. It is a part of the exercise and is always read with it.</summary>
public class ExerciseMuscle
{
    public int ExerciseId { get; set; }
    public Muscle Muscle { get; set; }
}

/// <summary>A planned workout: its exercises in order. Starting it makes a <see cref="WorkoutSession"/>.</summary>
public class WorkoutTemplate
{
    public int Id { get; set; }
    public string UserId { get; set; } = "";
    public string Name { get; set; } = "";
    public int SortOrder { get; set; }
    public bool IsArchived { get; set; }
    public List<TemplateExercise> Exercises { get; set; } = [];

    /// <summary>Set on a workout of a trainer's program, which is not one of the trainer's own templates (SPEC 14.1).</summary>
    public int? ProgramId { get; set; }
    public TrainingProgram? Program { get; set; }

    /// <summary>Set on a copy made by accepting a program, so that its finished workouts can be counted for the trainer.</summary>
    public int? AssignmentId { get; set; }
    public ProgramAssignment? Assignment { get; set; }
}

/// <summary>An exercise in a template with its plan: sets, repetitions and rest.</summary>
public class TemplateExercise
{
    public const int DefaultWorkingSets = 3;
    public const int DefaultRestSeconds = 120;

    public int Id { get; set; }
    public int TemplateId { get; set; }
    public WorkoutTemplate Template { get; set; } = null!;
    public int ExerciseId { get; set; }
    public Exercise Exercise { get; set; } = null!;
    public int SortOrder { get; set; }

    /// <summary>Null falls back to the profile's default working sets.</summary>
    public int? WorkingSets { get; set; }

    public int RepMin { get; set; } = 8;
    public int RepMax { get; set; } = 12;

    /// <summary>Null falls back to the profile's default rest.</summary>
    public int? RestSeconds { get; set; }

    /// <summary>The planned time of a set, for cardio and stretching (SPEC 14.12). Null for strength, which has repetitions.</summary>
    public int? DurationSeconds { get; set; }

    /// <summary>Contiguous exercises in a template sharing a non-null group id form one superset (SPEC section 7).</summary>
    public int? SupersetGroup { get; set; }

    /// <summary>Set when deleted; the row is hidden and can be restored for a while (undo), then purged.</summary>
    public DateTimeOffset? DeletedAt { get; set; }

    /// <summary>The same exercise with the same plan, for a copy of its template.</summary>
    public TemplateExercise Copy() => new()
    {
        ExerciseId = ExerciseId,
        SortOrder = SortOrder,
        WorkingSets = WorkingSets,
        RepMin = RepMin,
        RepMax = RepMax,
        RestSeconds = RestSeconds,
        DurationSeconds = DurationSeconds,
        SupersetGroup = SupersetGroup,
    };
}

/// <summary>A workout that was started. It is active until <see cref="EndedAt"/> is set.</summary>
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
public class SessionExercise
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

    public decimal WeightIncrementKg { get; set; }
    public int RestSeconds { get; set; } = TemplateExercise.DefaultRestSeconds;

    /// <summary>The planned time of a set, for cardio and stretching; null for strength.</summary>
    public int? DurationSeconds { get; set; }

    /// <summary>Contiguous exercises in a session sharing a non-null group id form one superset (SPEC section 7).</summary>
    public int? SupersetGroup { get; set; }

    public List<SetEntry> Sets { get; set; } = [];

    /// <summary>Set when deleted; the row is hidden and can be restored for a while (undo), then purged.</summary>
    public DateTimeOffset? DeletedAt { get; set; }
}

/// <summary>One logged set.</summary>
public class SetEntry
{
    public int Id { get; set; }
    public int SessionExerciseId { get; set; }
    public SessionExercise SessionExercise { get; set; } = null!;
    public int SetNumber { get; set; }
    public decimal WeightKg { get; set; }
    public int Reps { get; set; }

    /// <summary>How long it took, for cardio and stretching, whose weight and reps are 0. Null for strength.</summary>
    public int? DurationSeconds { get; set; }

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
}
