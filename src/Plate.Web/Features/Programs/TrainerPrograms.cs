using Plate.Core.Domain;
using Plate.Core.Text;
using Plate.Web.Data;
using Plate.Web.Features.Training;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Plate.Web.Features.Programs;

/// <summary>A program in the trainer's list, with how many workouts it has and how many people haven't declined it.</summary>
public record ProgramListItem(int Id, string Name, int Workouts, int People);

/// <summary>A person a program is assigned to, with everything the trainer may know about them.</summary>
/// <param name="WorkoutsDone">Finished workouts started from the program's copies; 0 unless accepted.</param>
public record AssignedPerson(int AssignmentId, string Email, AssignmentStatus Status, int WorkoutsDone);

/// <summary>
/// The trainer's side of programs (SPEC 14.1): making them, assigning them by email and seeing who accepted. Programs and
/// their workouts belong to the trainer, so the query filters guard them as they do any other row.
/// </summary>
public class TrainerPrograms(AppDbContext db, ICurrentUser currentUser, TimeProvider time)
{
    /// <summary>The trainer's programs by name.</summary>
    public Task<List<ProgramListItem>> ListAsync(CancellationToken ct) =>
        // The filter on assignments shows a person only their own, so the trainer's count looks past it. The trainer is
        // then named in the condition.
        db.Programs.IgnoreQueryFilters()
            .Where(p => p.UserId == UserId)
            .OrderBy(p => p.Name).ThenBy(p => p.Id)
            .Select(p => new ProgramListItem(p.Id, p.Name, p.Workouts.Count(w => !w.IsArchived), p.Assignments.Count(a => a.Status != AssignmentStatus.Declined)))
            .ToListAsync(ct);

    /// <summary>The program with its workouts in order, each with its exercises.</summary>
    public async Task<TrainingProgram> GetAsync(int id, CancellationToken ct) =>
        await db.Programs
            .Include(p => p.Workouts.Where(w => !w.IsArchived).OrderBy(w => w.SortOrder).ThenBy(w => w.Id)).ThenInclude(w => w.Exercises)
            .AsSplitQuery()
            .SingleOrDefaultAsync(p => p.Id == id, ct)
        ?? throw new NotFoundException();

    /// <summary>Makes a program without workouts.</summary>
    public async Task<TrainingProgram> CreateAsync(string? name, CancellationToken ct)
    {
        var program = new TrainingProgram { UserId = UserId, Name = TemplateService.CleanName(name) };
        db.Programs.Add(program);
        await db.SaveChangesAsync(ct);
        return program;
    }

    /// <summary>Changes the name and the description.</summary>
    public async Task<TrainingProgram> UpdateAsync(int id, string? name, string? description, CancellationToken ct)
    {
        var program = await FindAsync(id, ct);
        var text = description?.Trim();
        if (text?.Length > TrainingProgram.MaxDescriptionLength)
        {
            throw new ValidationException(new LocalText("A description can be at most {0} characters.", TrainingProgram.MaxDescriptionLength));
        }

        program.Name = TemplateService.CleanName(name);
        program.Description = string.IsNullOrEmpty(text) ? null : text;
        await db.SaveChangesAsync(ct);
        return program;
    }

    /// <summary>Deletes the program, its workouts and its assignments. People who accepted it keep their copies.</summary>
    public async Task DeleteAsync(int id, CancellationToken ct)
    {
        if (await db.Programs.Where(p => p.Id == id).ExecuteDeleteAsync(ct) == 0)
        {
            throw new NotFoundException();
        }
    }

    /// <summary>Adds an empty workout to the end of the program; its exercises are added in the template editor.</summary>
    public async Task<WorkoutTemplate> AddWorkoutAsync(int id, string? name, CancellationToken ct)
    {
        await FindAsync(id, ct);
        var last = await db.Templates.Where(t => t.ProgramId == id).MaxAsync(t => (int?)t.SortOrder, ct) ?? -1;
        var workout = new WorkoutTemplate { UserId = UserId, ProgramId = id, Name = TemplateService.CleanName(name), SortOrder = last + 1 };
        db.Templates.Add(workout);
        await db.SaveChangesAsync(ct);
        return workout;
    }

    /// <summary>
    /// Offers the program to the account with this email. A person who declined can be asked again. Saying that an email
    /// has no account tells the trainer who has one, so the page allows a limited number of tries (RateLimits.Assign).
    /// </summary>
    public async Task<string> AssignAsync(int id, string? email, CancellationToken ct)
    {
        await FindAsync(id, ct);
        if (!await db.TemplateExercises.AnyAsync(e => e.Template.ProgramId == id && !e.Template.IsArchived, ct))
        {
            throw new ValidationException("Add a workout with at least one exercise first.");
        }

        if (string.IsNullOrWhiteSpace(email))
        {
            throw new ValidationException("Enter a valid email address.");
        }

        // As Identity stores it, so capital letters don't matter.
        var normalized = email.Trim().ToUpperInvariant();
        var person = await db.Users.SingleOrDefaultAsync(u => u.NormalizedEmail == normalized, ct)
            ?? throw new ValidationException(new LocalText("There is no account with the email {0}.", email.Trim()));

        var taken = new ValidationException(new LocalText("{0} already has this program.", person.Email!));
        var assignment = await db.ProgramAssignments.IgnoreQueryFilters().SingleOrDefaultAsync(a => a.ProgramId == id && a.UserId == person.Id, ct);
        if (assignment is null)
        {
            assignment = new ProgramAssignment { ProgramId = id, UserId = person.Id };
            db.ProgramAssignments.Add(assignment);
        }
        else if (assignment.Status != AssignmentStatus.Declined)
        {
            throw taken;
        }

        assignment.Status = AssignmentStatus.Pending;
        assignment.AssignedAt = time.GetUtcNow();
        assignment.RespondedAt = null;
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException ex) when (ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
        {
            // A second tap assigned it after the check above.
            db.Entry(assignment).State = EntityState.Detached;
            throw taken;
        }

        return person.Email!;
    }

    /// <summary>
    /// Who has the program: their email, their answer and how many of its workouts they finished. This count is all that
    /// ever leaves another person's data, so nothing else of theirs is selected here.
    /// </summary>
    public async Task<List<AssignedPerson>> PeopleAsync(int id, CancellationToken ct)
    {
        await FindAsync(id, ct);
        return await db.ProgramAssignments.IgnoreQueryFilters()
            .Where(a => a.ProgramId == id)
            .Join(db.Users, a => a.UserId, u => u.Id, (a, u) => new { a.Id, u.Email, a.Status })
            .OrderBy(a => a.Email)
            .Select(a => new AssignedPerson(a.Id, a.Email!, a.Status,
                db.Sessions.Count(s => s.EndedAt != null && s.Template!.AssignmentId == a.Id)))
            .ToListAsync(ct);
    }

    /// <summary>Takes the program back from a person. Their copies, if they accepted, stay in their templates.</summary>
    public async Task RemovePersonAsync(int id, int assignmentId, CancellationToken ct)
    {
        await FindAsync(id, ct);
        await db.ProgramAssignments.IgnoreQueryFilters().Where(a => a.Id == assignmentId && a.ProgramId == id).ExecuteDeleteAsync(ct);
    }

    private string UserId => currentUser.UserId ?? throw new InvalidOperationException("No signed-in user.");

    /// <summary>The program, if it is the trainer's own. Everything that looks past a query filter calls this first.</summary>
    private async Task<TrainingProgram> FindAsync(int id, CancellationToken ct) =>
        await db.Programs.SingleOrDefaultAsync(p => p.Id == id, ct) ?? throw new NotFoundException();
}
