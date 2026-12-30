using System.Linq.Expressions;
using Microsoft.EntityFrameworkCore;
using Plate.Core.Domain;
using Plate.Web.Data;
using Plate.Web.Features.Diagnostics;

namespace Plate.Web.Features.Feedback;

public enum InboxKind
{
    Reports,
    RatedDown,
    Errors,
    RatedUp,

    /// <summary>The errors that are new in the running version (<see cref="FeedbackInbox.NewInThisVersion"/>).</summary>
    NewErrors,
}

/// <param name="Status"><see cref="Waiting"/>, <see cref="All"/> or one <see cref="FeedbackStatus"/>.</param>
/// <param name="Person">The account a report is from, or that an error last happened to.</param>
public record InboxFilter(string Status, DateTimeOffset Since, InboxKind? Kind = null, FeedbackArea? Area = null, string? Person = null, string? Search = null)
{
    public const string Waiting = "open", All = "all";
}

/// <summary>One line of the Inbox: a report or a rated parse, or an error.</summary>
/// <param name="Meal">What was typed, for a rating that came without words of its own.</param>
public record InboxItem(FeedbackRow? Report, string? Meal, ErrorEvent? Error)
{
    public DateTimeOffset At => Report?.CreatedAt ?? Error!.LastSeenAt;

    /// <summary>The page it opens, under /admin.</summary>
    public string Path => Report is { } r ? $"feedback/{r.Id}" : $"errors/{Error!.Id}";
}

/// <param name="Items">What waits for an answer, or what the filter asks for, newest first.</param>
/// <param name="Planned">Beside what waits: reports that are planned.</param>
public record InboxContent(IReadOnlyList<InboxItem> Items, IReadOnlyList<InboxItem> Planned)
{
    /// <summary>The next one to answer after this one: the one under it, or the first when it was the last or is a planned one.</summary>
    /// <param name="at">Its time, for the place of one that left the list by being opened (a new one among the new ones).</param>
    public InboxItem? After(string path, DateTimeOffset at)
    {
        var others = Items.Where(i => i.Path != path).ToList();
        var place = Items.ToList().FindIndex(i => i.Path == path);
        var next = place >= 0 ? others.Skip(place).FirstOrDefault() : Planned.Any(i => i.Path == path) ? null : others.FirstOrDefault(i => i.At < at);
        return next ?? others.FirstOrDefault();
    }
}

/// <summary>
/// What needs an answer, from every account in one list (SPEC 12): reports, parses rated down and errors. Reads ignore the
/// user filters, like <see cref="FeedbackAdmin"/>'s, so this is only for controllers under the admin policy.
/// </summary>
public class FeedbackInbox(AppDbContext db)
{
    public const int Max = 200;

    public async Task<InboxContent> ReadAsync(InboxFilter filter, CancellationToken ct)
    {
        var statuses = filter.Status switch
        {
            InboxFilter.All => Enum.GetValues<FeedbackStatus>(),
            InboxFilter.Waiting => [FeedbackStatus.New, FeedbackStatus.Seen, FeedbackStatus.NeedsInfo],
            _ => [Enum.Parse<FeedbackStatus>(filter.Status, ignoreCase: true)],
        };
        var reports = filter.Kind is InboxKind.Errors or InboxKind.NewErrors ? [] : await ReportsAsync(filter, statuses, ct);
        // An error has no area, and only "waiting" and "all" of the statuses say something about one.
        var errors = filter.Kind is null or InboxKind.Errors or InboxKind.NewErrors && filter.Area is null && filter.Status is InboxFilter.All or InboxFilter.Waiting ? await ErrorsAsync(filter, ct) : [];
        var planned = filter.Status == InboxFilter.Waiting && filter.Kind is not (InboxKind.Errors or InboxKind.NewErrors) ? await ReportsAsync(filter, [FeedbackStatus.Planned], ct) : [];
        return new InboxContent([.. reports.Concat(errors).OrderByDescending(i => i.At)], planned);
    }

    /// <summary>The accounts something here is from, by name, for the filter.</summary>
    public async Task<List<(string Id, string Name)>> PeopleAsync(CancellationToken ct)
    {
        var senders = db.Feedback.IgnoreQueryFilters().Select(f => f.UserId);
        var people = await db.Profiles.IgnoreQueryFilters().Where(p => senders.Contains(p.UserId) || db.ErrorEvents.Any(e => e.UserId == p.UserId))
            .Select(p => new { p.UserId, p.DisplayName }).ToListAsync(ct);
        return [.. people.Select(p => (p.UserId, p.DisplayName)).OrderBy(p => p.DisplayName, StringComparer.CurrentCultureIgnoreCase)];
    }

    private async Task<List<InboxItem>> ReportsAsync(InboxFilter filter, IReadOnlyCollection<FeedbackStatus> statuses, CancellationToken ct)
    {
        var query = db.Feedback.IgnoreQueryFilters().AsNoTracking().Where(f => statuses.Contains(f.Status) && f.CreatedAt >= filter.Since);
        query = filter.Kind switch
        {
            InboxKind.Reports => query.Where(f => f.Source != FeedbackSource.ParseRating),
            InboxKind.RatedDown => query.Where(f => f.Source == FeedbackSource.ParseRating && f.Rating == FeedbackRating.Down),
            InboxKind.RatedUp => query.Where(f => f.Source == FeedbackSource.ParseRating && f.Rating == FeedbackRating.Up),
            _ => FeedbackAdmin.WorthALook(query),
        };
        if (filter.Area is { } area)
        {
            query = query.Where(f => f.Area == area);
        }

        if (filter.Person is { } person)
        {
            query = query.Where(f => f.UserId == person);
        }

        if (Pattern(filter.Search) is { } text)
        {
            query = query.Where(f => EF.Functions.ILike(f.Message!, text, "\\") || EF.Functions.ILike(f.Reply!, text, "\\")
                || (f.Source == FeedbackSource.ParseRating && db.ParseRuns.IgnoreQueryFilters().Any(r => r.Id == f.ParseRunId && EF.Functions.ILike(r.Text, text, "\\"))));
        }

        var names = db.Profiles.IgnoreQueryFilters();
        var runs = db.ParseRuns.IgnoreQueryFilters();
        var found = await query.OrderByDescending(f => f.CreatedAt).Take(Max)
            .Select(f => new
            {
                Row = new FeedbackRow(f.Id, f.CreatedAt, names.Where(p => p.UserId == f.UserId).Select(p => p.DisplayName).FirstOrDefault() ?? "?",
                    f.Source, f.Kind, f.Area, f.Status, f.Rating, f.Reasons, f.Message, f.Reply != null, f.Attachment != null, f.ParseRunId),
                Meal = f.Source == FeedbackSource.ParseRating ? runs.Where(r => r.Id == f.ParseRunId).Select(r => r.Text).FirstOrDefault() : null,
            })
            .ToListAsync(ct);
        return found.ConvertAll(f => new InboxItem(f.Row, f.Meal, null));
    }

    /// <summary>
    /// First seen in the running version, or dealt with in an earlier one and happening in it again. A failure that a page
    /// handled itself comes without a version (<see cref="ErrorRecorder"/>) and counts when it was first seen, or came back,
    /// since the app started.
    /// </summary>
    public static Expression<Func<ErrorEvent, bool>> NewInThisVersion { get; } = e =>
        e.FirstVersion == AppVersion.Current || (e.DealtWithVersion != null && e.DealtWithVersion != AppVersion.Current && e.LastVersion == AppVersion.Current)
        || (e.FirstVersion == null && e.FirstSeenAt >= AppVersion.RunningSince.ToUniversalTime())
        || (e.DealtWithVersion != null && e.DealtWithVersion != AppVersion.Current && e.LastVersion == null && e.LastSeenAt >= AppVersion.RunningSince.ToUniversalTime());

    private async Task<List<InboxItem>> ErrorsAsync(InboxFilter filter, CancellationToken ct)
    {
        var query = db.ErrorEvents.AsNoTracking().Where(e => e.LastSeenAt >= filter.Since);
        if (filter.Status == InboxFilter.Waiting)
        {
            query = query.Where(e => e.DealtWithAt == null);
        }

        if (filter.Kind == InboxKind.NewErrors)
        {
            query = query.Where(NewInThisVersion);
        }

        if (filter.Person is { } person)
        {
            query = query.Where(e => e.UserId == person);
        }

        if (Pattern(filter.Search) is { } text)
        {
            query = query.Where(e => EF.Functions.ILike(e.Message, text, "\\") || EF.Functions.ILike(e.Type, text, "\\") || EF.Functions.ILike(e.Path!, text, "\\"));
        }

        return (await query.OrderByDescending(e => e.LastSeenAt).Take(Max).ToListAsync(ct)).ConvertAll(e => new InboxItem(null, null, e));
    }

    /// <summary>The text anywhere, with the pattern's own signs taken literally; null when there is nothing to look for.</summary>
    private static string? Pattern(string? search) =>
        string.IsNullOrWhiteSpace(search) ? null : "%" + search.Trim().Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_") + "%";
}
