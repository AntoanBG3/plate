namespace Plate.Core.Domain;

/// <summary>A trainer's program: a named set of workouts given to other people to follow (SPEC 14.1).</summary>
public class TrainingProgram
{
    public const int MaxDescriptionLength = 500;

    public int Id { get; set; }

    /// <summary>The trainer who made it.</summary>
    public string UserId { get; set; } = "";

    public string Name { get; set; } = "";

    /// <summary>How to follow it ("three times a week, with a day of rest between"); null when the trainer wrote nothing.</summary>
    public string? Description { get; set; }

    public List<WorkoutTemplate> Workouts { get; set; } = [];
    public List<ProgramAssignment> Assignments { get; set; } = [];
}

/// <summary>What the person answered to a program their trainer gave them.</summary>
public enum AssignmentStatus
{
    Pending,
    Accepted,

    /// <summary>Refused, or left after accepting.</summary>
    Declined,
}

/// <summary>A program given to one person. Accepting it copies the workouts into that person's own templates.</summary>
public class ProgramAssignment
{
    public int Id { get; set; }
    public int ProgramId { get; set; }
    public TrainingProgram Program { get; set; } = null!;

    /// <summary>The person it was given to, not the trainer.</summary>
    public string UserId { get; set; } = "";

    public AssignmentStatus Status { get; set; }
    public DateTimeOffset AssignedAt { get; set; }

    /// <summary>When the person accepted or declined; null while the answer is awaited.</summary>
    public DateTimeOffset? RespondedAt { get; set; }
}
