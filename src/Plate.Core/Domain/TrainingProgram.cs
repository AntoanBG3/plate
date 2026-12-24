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
    public List<ProgramComment> Comments { get; set; } = [];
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

    /// <summary>When the newest comment the person has read was written; null when they have read none.</summary>
    public DateTimeOffset? CommentsSeenAt { get; set; }
}

/// <summary>What the trainer says about a program to the people who have it (SPEC 14.1).</summary>
public class ProgramComment
{
    public const int MaxTextLength = 500;

    public int Id { get; set; }
    public int ProgramId { get; set; }
    public TrainingProgram Program { get; set; } = null!;

    /// <summary>The one person it is for; null when it is for everyone with the program.</summary>
    public int? AssignmentId { get; set; }
    public ProgramAssignment? Assignment { get; set; }

    public string Text { get; set; } = "";
    public DateTimeOffset CreatedAt { get; set; }
}
