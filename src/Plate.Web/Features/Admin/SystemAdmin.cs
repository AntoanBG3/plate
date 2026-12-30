using Microsoft.EntityFrameworkCore;
using Plate.Core.Admin;
using Plate.Web.Data;
using Plate.Web.Features.Feedback;
using Plate.Web.ViewModels;

namespace Plate.Web.Features.Admin;

/// <summary>What the admin area's System place shows beside its pages (SPEC 12).</summary>
public class SystemAdmin(AppDbContext db, UsageAdmin usage)
{
    /// <summary>The list its pages stand beside, which two controllers show.</summary>
    private const string List = "~/Views/Admin/_System.cshtml";

    /// <param name="open">The page that is open, by the last part of its address; null for the list alone.</param>
    public async Task<AdminList> ListAsync(string? open, CancellationToken ct)
    {
        var openErrors = db.ErrorEvents.Where(e => e.DealtWithAt == null);
        var services = await usage.ServicesAsync(ct);
        return new(List, new AdminSystem(await usage.WeekAsync(ct), await openErrors.CountAsync(ct), await openErrors.CountAsync(FeedbackInbox.NewInThisVersion, ct), services.Services.Sum(s => s.Count), services.Services.Sum(s => s.Failures), services.Counting), open);
    }
}
