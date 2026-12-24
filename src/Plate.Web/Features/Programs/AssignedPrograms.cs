using Plate.Core.Domain;
using Plate.Core.Training;
using Plate.Web.Data;
using Microsoft.EntityFrameworkCore;

namespace Plate.Web.Features.Programs;

/// <summary>A program in the user's list, with the name of the trainer.</summary>
/// <param name="NewComments">The trainer's comments the user hasn't read yet.</param>
public record AssignedProgramListItem(int Id, string Name, string Trainer, int Workouts, AssignmentStatus Status, int NewComments = 0);

/// <param name="ForYou">Written to this user only, and not to everyone with the program.</param>
/// <param name="IsNew">Not read before this page was opened.</param>
public record ReceivedComment(int Id, string Text, bool ForYou, bool IsNew, DateTimeOffset CreatedAt);

/// <param name="Workouts">What accepting would add; empty once accepted, when the user has copies of their own.</param>
/// <param name="WorkoutsDone">The same number the trainer sees.</param>
/// <param name="Comments">The trainer's, for everyone and for this user, the newest first.</param>
public record AssignedProgram(int Id, string Name, string? Description, string Trainer, AssignmentStatus Status, IReadOnlyList<WorkoutTemplate> Workouts, int WorkoutsDone,
    IReadOnlyList<ReceivedComment> Comments);

/// <summary>
/// The programs trainers have assigned to the signed-in user (SPEC 14.1): what is in them, accepting and declining. A
/// program belongs to its trainer, so it is read past the query filters, and only through an assignment of this user's.
/// </summary>
public class AssignedPrograms(AppDbContext db, ICurrentUser currentUser, TimeProvider time)
{
    /// <summary>The user's programs that wait for an answer or are accepted, the newest first.</summary>
    public Task<List<AssignedProgramListItem>> ListAsync(CancellationToken ct) =>
        db.ProgramAssignments.IgnoreQueryFilters()
            .Where(a => a.UserId == UserId && a.Status != AssignmentStatus.Declined)
            .OrderByDescending(a => a.AssignedAt)
            .Select(a => new AssignedProgramListItem(
                a.Id,
                a.Program.Name,
                db.Profiles.Where(p => p.UserId == a.Program.UserId).Select(p => p.DisplayName).First(),
                a.Program.Workouts.Count(w => !w.IsArchived),
                a.Status,
                a.Program.Comments.Count(c => (c.AssignmentId == null || c.AssignmentId == a.Id) && (a.CommentsSeenAt == null || c.CreatedAt > a.CommentsSeenAt))))
            .ToListAsync(ct);

    /// <summary>One of the programs assigned to the user, or not found.</summary>
    public async Task<AssignedProgram> GetAsync(int id, CancellationToken ct)
    {
        var assignment = await FindAsync(id, ct);
        var program = await db.Programs.IgnoreQueryFilters()
            .Where(p => p.Id == assignment.ProgramId)
            .Select(p => new { p.Name, p.Description, Trainer = db.Profiles.Where(x => x.UserId == p.UserId).Select(x => x.DisplayName).First() })
            .SingleOrDefaultAsync(ct) ?? throw new NotFoundException(); // deleted in the meantime
        return new AssignedProgram(id, program.Name, program.Description, program.Trainer, assignment.Status,
            assignment.Status == AssignmentStatus.Pending ? await WorkoutsAsync(assignment.ProgramId, ct) : [],
            await db.Sessions.CountAsync(s => s.EndedAt != null && s.Template!.AssignmentId == id, ct),
            await CommentsOf(assignment)
                .OrderByDescending(c => c.CreatedAt).ThenByDescending(c => c.Id)
                .Select(c => new ReceivedComment(c.Id, c.Text, c.AssignmentId != null, assignment.CommentsSeenAt == null || c.CreatedAt > assignment.CommentsSeenAt, c.CreatedAt))
                .ToListAsync(ct));
    }

    /// <summary>
    /// Marks the comments up to this one as read. The page sends it once it is on the screen: a page only loaded ahead
    /// (nav.js) hasn't been read, and a comment written since then is still new.
    /// </summary>
    public async Task SeenAsync(int id, int commentId, CancellationToken ct)
    {
        var assignment = await FindAsync(id, ct);
        var written = await CommentsOf(assignment).Where(c => c.Id == commentId).Select(c => (DateTimeOffset?)c.CreatedAt).SingleOrDefaultAsync(ct);
        if (written > (assignment.CommentsSeenAt ?? DateTimeOffset.MinValue))
        {
            assignment.CommentsSeenAt = written;
            await db.SaveChangesAsync(ct);
        }
    }

    /// <summary>
    /// Copies the program's workouts, as they are now, to the end of the user's templates. From then on they are the user's
    /// own: later changes to the program don't reach them.
    /// </summary>
    public async Task AcceptAsync(int id, CancellationToken ct)
    {
        var assignment = await FindAsync(id, ct);
        var workouts = await WorkoutsAsync(assignment.ProgramId, ct);
        if (!workouts.Any(w => w.Exercises.Count > 0))
        {
            // The trainer emptied it after assigning it. Copies are made only here, so it would stay empty for good.
            throw new ValidationException("There are no exercises in this program yet.");
        }

        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        // Only one of two taps finds the assignment still pending, so the workouts are never copied twice.
        var accepted = await db.ProgramAssignments.Where(a => a.Id == id && a.Status == AssignmentStatus.Pending)
            .ExecuteUpdateAsync(s => s
                .SetProperty(a => a.Status, AssignmentStatus.Accepted)
                .SetProperty(a => a.RespondedAt, time.GetUtcNow()), ct);
        if (accepted == 0)
        {
            // The other tap accepted it; if the trainer took it back meanwhile, there is nothing to accept any more.
            await FindAsync(id, ct);
            return;
        }

        var exercises = await OwnExercisesAsync(workouts, ct);
        var order = await db.Templates.MaxAsync(t => (int?)t.SortOrder, ct) ?? -1;
        foreach (var workout in workouts)
        {
            var copy = new WorkoutTemplate { UserId = UserId, AssignmentId = id, Name = workout.Name, SortOrder = ++order };
            foreach (var planned in workout.Exercises)
            {
                var exercise = planned.Copy();
                if (exercises.GetValueOrDefault(planned.ExerciseId) is { } own)
                {
                    exercise.ExerciseId = own.Id;
                    if (own.Category != planned.Exercise.Category)
                    {
                        // Theirs with this name is of another kind, so the trainer's time or repetitions don't fit it.
                        exercise.DurationSeconds = TimedExercise.PlanFor(own.Category).DurationSeconds;
                    }
                }

                copy.Exercises.Add(exercise);
            }

            db.Templates.Add(copy);
        }

        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
    }

    /// <summary>
    /// Refuses the program, or leaves it after accepting. The copied workouts stay, but are cut off from the program, so
    /// the trainer no longer sees how many of them are done.
    /// </summary>
    public async Task DeclineAsync(int id, CancellationToken ct)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        // The status first: it waits for an accept that is still copying, so its workouts are there to be cut off.
        var declined = await db.ProgramAssignments.Where(a => a.Id == id && a.Status != AssignmentStatus.Declined)
            .ExecuteUpdateAsync(s => s
                .SetProperty(a => a.Status, AssignmentStatus.Declined)
                .SetProperty(a => a.RespondedAt, time.GetUtcNow()), ct);
        if (declined == 0)
        {
            throw new NotFoundException();
        }

        await db.Templates.Where(t => t.AssignmentId == id).ExecuteUpdateAsync(s => s.SetProperty(t => t.AssignmentId, (int?)null), ct);
        await transaction.CommitAsync(ct);
    }

    private string UserId => currentUser.UserId ?? throw new InvalidOperationException("No signed-in user.");

    /// <summary>The comments the holder of this assignment may read: those for everyone and those for them.</summary>
    private IQueryable<ProgramComment> CommentsOf(ProgramAssignment assignment) =>
        db.ProgramComments.IgnoreQueryFilters().Where(c => c.ProgramId == assignment.ProgramId && (c.AssignmentId == null || c.AssignmentId == assignment.Id));

    /// <summary>The user's own assignment, by the query filter; another person's is not found, nor is a declined one.</summary>
    private async Task<ProgramAssignment> FindAsync(int id, CancellationToken ct) =>
        await db.ProgramAssignments.SingleOrDefaultAsync(a => a.Id == id && a.Status != AssignmentStatus.Declined, ct) ?? throw new NotFoundException();

    /// <summary>
    /// The program's workouts with their exercises, in order. Sets and rest the trainer left empty stand for the trainer's
    /// defaults, which is what the trainer saw in the editor, so those are filled in here.
    /// </summary>
    private async Task<List<WorkoutTemplate>> WorkoutsAsync(int programId, CancellationToken ct)
    {
        var workouts = await db.Templates.IgnoreQueryFilters().AsNoTracking()
            .Where(t => t.ProgramId == programId && !t.IsArchived)
            .OrderBy(t => t.SortOrder).ThenBy(t => t.Id)
            // Deleted exercises are normally hidden by a filter as well.
            .Include(t => t.Exercises.Where(e => e.DeletedAt == null).OrderBy(e => e.SortOrder)).ThenInclude(e => e.Exercise)
            .AsSplitQuery()
            .ToListAsync(ct);
        var defaults = await db.Programs.IgnoreQueryFilters()
            .Where(p => p.Id == programId)
            .Join(db.Profiles, p => p.UserId, x => x.UserId, (p, x) => new { x.DefaultWorkingSets, x.DefaultRestSeconds })
            .SingleOrDefaultAsync(ct) ?? throw new NotFoundException(); // deleted in the meantime
        foreach (var exercise in workouts.SelectMany(w => w.Exercises))
        {
            exercise.WorkingSets ??= defaults.DefaultWorkingSets;
            exercise.RestSeconds ??= defaults.DefaultRestSeconds;
        }

        return workouts;
    }

    /// <summary>
    /// The user's exercise for each custom one of the trainer's, which the user can't see: one with the same name if there
    /// is any, otherwise a new custom exercise like it. Shared exercises are the same for everyone and aren't listed.
    /// </summary>
    private async Task<Dictionary<int, Exercise>> OwnExercisesAsync(List<WorkoutTemplate> workouts, CancellationToken ct)
    {
        var own = new Dictionary<int, Exercise>();
        foreach (var custom in workouts.SelectMany(w => w.Exercises).Select(e => e.Exercise).Where(e => e.OwnerUserId is not null).DistinctBy(e => e.Id))
        {
            var name = custom.Name.ToLowerInvariant();
            var exercise = await db.Exercises.FirstOrDefaultAsync(e => !e.IsArchived && e.Name.ToLower() == name, ct);
            if (exercise is null)
            {
                exercise = new Exercise
                {
                    OwnerUserId = UserId,
                    Name = custom.Name,
                    PrimaryMuscle = custom.PrimaryMuscle,
                    SecondaryMuscles = [.. custom.SecondaryMuscles],
                    Equipment = custom.Equipment,
                    Category = custom.Category,
                    Description = custom.Description,
                    VideoUrl = custom.VideoUrl,
                    Met = custom.Met,
                };
                db.Exercises.Add(exercise);
                // The trainer's own exercise is behind the query filter, and so is its photo.
                var photo = await db.ExercisePhotos.IgnoreQueryFilters().AsNoTracking().SingleOrDefaultAsync(p => p.ExerciseId == custom.Id, ct);
                if (photo is not null)
                {
                    db.ExercisePhotos.Add(new ExercisePhoto { Exercise = exercise, ContentType = photo.ContentType, Bytes = photo.Bytes, UpdatedAt = photo.UpdatedAt });
                }

                await db.SaveChangesAsync(ct);
            }

            own[custom.Id] = exercise;
        }

        return own;
    }
}
