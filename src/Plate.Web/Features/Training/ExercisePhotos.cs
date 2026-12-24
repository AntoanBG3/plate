using Plate.Core.Domain;
using Plate.Web.Data;
using Microsoft.EntityFrameworkCore;

namespace Plate.Web.Features.Training;

/// <summary>The photos of exercises (SPEC 14.12). Everyone sees those of the shared library; one's own can be changed.</summary>
public class ExercisePhotos(AppDbContext db, ICurrentUser currentUser, TimeProvider time)
{
    public Task<ExercisePhoto?> GetAsync(int exerciseId, CancellationToken ct) =>
        db.ExercisePhotos.AsNoTracking().SingleOrDefaultAsync(p => p.ExerciseId == exerciseId, ct);

    /// <summary>The address of the photo, or null without one. It changes with the photo, so that it can be cached.</summary>
    public async Task<string?> UrlAsync(int exerciseId, CancellationToken ct)
    {
        var updatedAt = await db.ExercisePhotos.Where(p => p.ExerciseId == exerciseId).Select(p => (DateTimeOffset?)p.UpdatedAt).SingleOrDefaultAsync(ct);
        return updatedAt is { } at ? $"/train/exercises/{exerciseId}/photo?v={at.ToUnixTimeSeconds()}" : null;
    }

    /// <summary>Checks a photo by its content, before anything is saved.</summary>
    public static string CheckType(byte[] bytes)
    {
        if (bytes.Length > ExercisePhoto.MaxBytes)
        {
            throw new ValidationException("That photo is too large.");
        }

        return ImageSniffer.ContentType(bytes) ?? throw new ValidationException("Attach a photo (JPEG, PNG or WebP).");
    }

    /// <summary>Sets or replaces the photo of the user's own exercise.</summary>
    public async Task SetAsync(int exerciseId, byte[] bytes, CancellationToken ct)
    {
        var type = CheckType(bytes);
        await CheckOwnAsync(exerciseId, ct);
        var photo = await db.ExercisePhotos.SingleOrDefaultAsync(p => p.ExerciseId == exerciseId, ct);
        if (photo is null)
        {
            photo = new ExercisePhoto { ExerciseId = exerciseId };
            db.ExercisePhotos.Add(photo);
        }

        photo.ContentType = type;
        photo.Bytes = bytes;
        photo.UpdatedAt = time.GetUtcNow();
        await db.SaveChangesAsync(ct);
    }

    public async Task RemoveAsync(int exerciseId, CancellationToken ct)
    {
        await CheckOwnAsync(exerciseId, ct);
        await db.ExercisePhotos.Where(p => p.ExerciseId == exerciseId).ExecuteDeleteAsync(ct);
    }

    private async Task CheckOwnAsync(int exerciseId, CancellationToken ct)
    {
        var userId = currentUser.UserId ?? throw new InvalidOperationException("No signed-in user.");
        if (!await db.Exercises.AnyAsync(e => e.Id == exerciseId && e.OwnerUserId == userId, ct))
        {
            throw new NotFoundException("Exercise not found.");
        }
    }
}
