using Plate.Core.Text;
using Plate.Web.Features.Localization;
using Plate.Web.Data;
using Plate.Web.Features;
using Plate.Web.Features.Export;
using Plate.Web.Features.Profile;
using Plate.Web.ViewModels;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

namespace Plate.Web.Controllers;

[Route("settings")]
public class SettingsController(
    ProfileService profiles,
    Plate.Web.Features.Food.NutritionTargets targets,
    DataExport export,
    UserManager<AppUser> users,
    SignInManager<AppUser> signIn,
    Plate.Web.Features.Feedback.FeedbackService feedback,
    Plate.Web.Features.Push.PushSubscriptions push,
    Plate.Web.Features.Push.PushKeys pushKeys,
    ILogger<SettingsController> logger) : Controller
{
    // Settings is a short hub of rows that each open one page (SPEC 7). Each page posts only its own fields, so a
    // page never overwrites what another one owns; the whole profile is still validated on every save.
    [HttpGet("")]
    public async Task<IActionResult> Index(CancellationToken ct)
    {
        var user = await users.GetUserAsync(User);
        ViewData["Email"] = user?.Email;
        ViewData["PasskeyCount"] = user is null ? 0 : (await users.GetPasskeysAsync(user)).Count;
        ViewData["UnreadFeedback"] = await feedback.UnreadRepliesAsync(ct);
        var profile = await profiles.GetAsync(ct);
        ViewData["ReminderReaches"] = profile.WeighInReminder && await push.AnyAsync(ct);
        return View(profile);
    }

    [HttpGet("profile")]
    public async Task<IActionResult> Profile(CancellationToken ct)
    {
        ViewData["Email"] = (await users.GetUserAsync(User))?.Email;
        return View(await profiles.GetAsync(ct));
    }

    [HttpPost("profile")]
    public async Task<IActionResult> Profile(ProfileForm form, bool autosave, CancellationToken ct)
    {
        await targets.CaptureHistoryAsync(ct);
        await profiles.UpdateAsync(p =>
        {
            p.DisplayName = form.DisplayName?.Trim() ?? "";
            p.Sex = form.Sex;
            p.HeightCm = form.HeightCm;
            p.BirthYear = form.BirthYear;
        }, ct);
        await targets.ForTodayAsync(ct);
        return Saved(autosave, "/settings/profile");
    }

    public record ProfileForm(string? DisplayName, Plate.Core.Domain.Sex? Sex, int? HeightCm, int? BirthYear);

    [HttpGet("goal")]
    public async Task<IActionResult> Goal(CancellationToken ct)
    {
        ViewData["Targets"] = await targets.ForTodayAsync(ct);
        return View(await profiles.GetAsync(ct));
    }

    [HttpPost("goal")]
    public async Task<IActionResult> Goal(GoalForm form, bool autosave, CancellationToken ct)
    {
        if (Plate.Core.Domain.ProfileRules.MissingRateError(form.Goal, form.TargetRatePercentPerWeek) is { } missingRate)
        {
            throw new ValidationException(missingRate);
        }

        var today = await profiles.TodayAsync(ct);
        await targets.CaptureHistoryAsync(ct);
        await profiles.UpdateAsync(p =>
        {
            p.ActivityLevel = form.ActivityLevel;
            p.InitialMaintenanceKcal = form.InitialMaintenanceKcal;
            Plate.Core.Nutrition.CutCheck.SetGoal(p, form.Goal, form.TargetRatePercentPerWeek ?? 0, today, weightKg: null);
            // Maintain has no goal weight, but keeps the last one for when a cut or bulk is chosen again. Otherwise the field
            // on the page decides; its script drops an old one that doesn't fit the new goal.
            if (form.Goal != Plate.Core.Domain.Goal.Maintain) p.GoalWeightKg = form.GoalWeightKg;
            p.ProteinGramsPerKg = form.ProteinGramsPerKg;
        }, ct);
        var daily = await targets.ForTodayAsync(ct);
        if (autosave && Request.Headers.ContainsKey("HX-Request"))
        {
            // Nothing to swap but today's protein numbers and the warning under the field, sent out of band.
            return PartialView("_ProteinNote", new ProteinNoteViewModel(await profiles.GetAsync(ct), daily, OutOfBand: true));
        }

        return Saved(autosave, "/settings/goal");
    }

    public record GoalForm(
        Plate.Core.Domain.ActivityLevel? ActivityLevel,
        int? InitialMaintenanceKcal,
        Plate.Core.Domain.Goal Goal,
        decimal? TargetRatePercentPerWeek,
        decimal? GoalWeightKg,
        decimal? ProteinGramsPerKg);

    [HttpGet("features")]
    public async Task<IActionResult> Features(CancellationToken ct) => View(await profiles.GetAsync(ct));

    [HttpPost("features")]
    public async Task<IActionResult> Features(Plate.Core.Domain.HiddenFeatures feature, bool enabled, bool autosave, CancellationToken ct)
    {
        if (!ModelState.IsValid || !Plate.Core.Domain.FeatureSwitches.All.Any(f => f.Key == feature)) return BadRequest();
        await profiles.SetFeatureAsync(feature, enabled, ct);
        return Saved(autosave, "/settings/features");
    }

    [HttpGet("training")]
    public async Task<IActionResult> Training(CancellationToken ct) => View(await profiles.GetAsync(ct));

    [HttpPost("training")]
    public async Task<IActionResult> Training(TrainingForm form, bool autosave, CancellationToken ct)
    {
        await profiles.UpdateAsync(p =>
        {
            p.DefaultWeightIncrementKg = form.DefaultWeightIncrementKg ?? Plate.Core.Domain.UserProfile.DefaultIncrementKg;
            p.DefaultWorkingSets = form.DefaultWorkingSets ?? Plate.Core.Domain.TemplateExercise.DefaultWorkingSets;
            p.DefaultRestSeconds = form.DefaultRestSeconds ?? Plate.Core.Domain.TemplateExercise.DefaultRestSeconds;
            p.BarWeightKg = form.BarWeightKg ?? Plate.Core.Domain.UserProfile.DefaultBarWeightKg;
            p.PlatesKg = (form.PlatesKg ?? []).Distinct().OrderDescending().ToList();
            p.TrackRpe = form.TrackRpe;
            // A page opened before these existed doesn't send them.
            p.EffortScale = form.EffortScale ?? p.EffortScale;
            p.ShowWorkoutsOnToday = form.ShowWorkoutsOnToday ?? p.ShowWorkoutsOnToday;
        }, ct);
        return Saved(autosave, "/settings/training");
    }

    public record TrainingForm(decimal? DefaultWeightIncrementKg, int? DefaultWorkingSets, int? DefaultRestSeconds, decimal? BarWeightKg, List<decimal>? PlatesKg, bool TrackRpe = false, bool? ShowWorkoutsOnToday = null, Plate.Core.Domain.EffortScale? EffortScale = null);

    [HttpGet("notifications")]
    public async Task<IActionResult> Notifications(CancellationToken ct)
    {
        ViewData["PushKey"] = await pushKeys.PublicKeyAsync(ct);
        return View(await profiles.GetAsync(ct));
    }

    [HttpPost("notifications")]
    public async Task<IActionResult> Notifications(NotificationsForm form, bool autosave, CancellationToken ct)
    {
        await profiles.UpdateAsync(p =>
        {
            p.WeighInReminder = form.WeighInReminder;
            p.WeighInReminderTime = form.WeighInReminderTime ?? p.WeighInReminderTime;
            p.WeighInReminderDays = (form.Days ?? []).Aggregate(Plate.Core.Reminders.WeekDays.None, (all, day) => all | day);
            p.RestAlerts = form.RestAlerts;
        }, ct);
        return Saved(autosave, "/settings/notifications");
    }

    public record NotificationsForm(bool WeighInReminder, TimeOnly? WeighInReminderTime, List<Plate.Core.Reminders.WeekDays>? Days, bool RestAlerts);

    [HttpGet("general")]
    public async Task<IActionResult> General(CancellationToken ct) => View(await profiles.GetAsync(ct));

    [HttpPost("time-zone")]
    public async Task<IActionResult> TimeZone(string? timeZoneId, bool autosave, CancellationToken ct)
    {
        await profiles.UpdateAsync(p => p.TimeZoneId = string.IsNullOrWhiteSpace(timeZoneId) ? Plate.Core.Domain.UserProfile.DefaultTimeZoneId : timeZoneId.Trim(), ct);
        return Saved(autosave, "/settings/general");
    }

    [HttpGet("security")]
    public async Task<IActionResult> Security()
    {
        var user = await users.GetUserAsync(User) ?? throw new NotFoundException();
        return View(await users.GetPasskeysAsync(user));
    }

    /// <summary>A page saving itself on change gets an empty answer; without script, the page again with a notice.</summary>
    private IActionResult Saved(bool autosave, string page)
    {
        if (autosave && Request.Headers.ContainsKey("HX-Request"))
        {
            return NoContent();
        }

        TempData.Notice("Profile saved.");
        return Redirect(page);
    }

    [HttpPost("appearance")]
    public async Task<IActionResult> Appearance(Plate.Core.Domain.Theme theme, Plate.Core.Domain.Language language, CancellationToken ct)
    {
        await profiles.UpdateAsync(p =>
        {
            p.Theme = theme;
            p.Language = language;
        }, ct);
        return Redirect("/settings/general");
    }

    /// <summary>The checkbox posts "true" before its hidden "false", so the first value is the choice.</summary>
    [HttpPost("weekly-summary")]
    public async Task<IActionResult> WeeklySummary(bool enabled, CancellationToken ct)
    {
        await profiles.UpdateAsync(p => p.WeeklySummaryEnabled = enabled, ct);
        return Redirect("/settings/general");
    }

    /// <summary>How to add Plate to the Home Screen; install.js shows the steps for this browser.</summary>
    [HttpGet("install")]
    public IActionResult Install() => View();

    [HttpGet("export")]
    public async Task<IActionResult> Export(CancellationToken ct)
    {
        var today = await profiles.TodayAsync(ct);
        return File(await export.ZipAsync(ct), "application/zip", $"plate-{today:yyyy-MM-dd}.zip");
    }

    [HttpPost("password")]
    [EnableRateLimiting(RateLimits.Sensitive)]
    public async Task<IActionResult> ChangePassword(string currentPassword, string newPassword, string confirmPassword)
    {
        if (newPassword != confirmPassword)
        {
            throw new ValidationException("The new passwords do not match.");
        }

        var user = await users.GetUserAsync(User) ?? throw new NotFoundException();
        var result = await users.ChangePasswordAsync(user, currentPassword ?? "", newPassword ?? "");
        if (!result.Succeeded)
        {
            // Identity's own descriptions are English only; the errors a user can hit here get our sentences.
            var error = result.Errors.First();
            throw new ValidationException(error.Code switch
            {
                "PasswordMismatch" => "The current password is wrong.",
                "PasswordTooShort" => "The new password needs at least 12 characters.",
                _ => error.Description,
            });
        }

        logger.LogInformation("Password changed: user {UserId}", user.Id);
        // Changing the password updates the security stamp; sign in again so this device stays logged in.
        await signIn.SignInAsync(user, isPersistent: true);
        TempData.Notice("Password changed. Other devices will be signed out.");
        return Redirect("/settings/security");
    }

    [HttpPost("logout-everywhere")]
    public async Task<IActionResult> LogoutEverywhere(CancellationToken ct)
    {
        var user = await users.GetUserAsync(User) ?? throw new NotFoundException();
        await push.RemoveAllAsync(ct);
        await users.UpdateSecurityStampAsync(user);
        await signIn.SignOutAsync();
        await Plate.Web.Features.Admin.AdminUnlock.ForgetAsync(HttpContext);
        logger.LogInformation("Signed out everywhere: user {UserId}", user.Id);
        return Redirect("/account/login");
    }
}
