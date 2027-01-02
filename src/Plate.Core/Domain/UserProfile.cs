namespace Plate.Core.Domain;

public class UserProfile
{
    public const string DefaultTimeZoneId = "Europe/Sofia";
    public const decimal DefaultIncrementKg = 2.5m;
    public const decimal DefaultBarWeightKg = 20m;

    public HiddenFeatures HiddenFeatures { get; set; } = FeatureSwitches.Defaults;
    public string UserId { get; set; } = "";
    public string DisplayName { get; set; } = "";
    public string TimeZoneId { get; set; } = DefaultTimeZoneId;
    public int? HeightCm { get; set; }
    public Sex? Sex { get; set; }
    public int? BirthYear { get; set; }

    /// <summary>Used only for the starting maintenance estimate; null counts as inactive.</summary>
    public ActivityLevel? ActivityLevel { get; set; }

    public int? InitialMaintenanceKcal { get; set; }
    public Goal Goal { get; set; } = Goal.Maintain;
    public decimal TargetRatePercentPerWeek { get; set; }

    /// <summary>The weight a cut or bulk is meant to reach; null when none is set. Not used on Maintain (SPEC 5.6).</summary>
    public decimal? GoalWeightKg { get; set; }

    /// <summary>
    /// The day the goal or its pace last changed; null when it never has. The weight before it moved by another plan, so
    /// the recommendations don't judge the new one by it (SPEC 5.13).
    /// </summary>
    public DateOnly? GoalChangedOn { get; set; }

    /// <summary>
    /// The plan as it was before today's first change, so that going back to it the same day (a wrong tap saves at once)
    /// counts as no change. Read only while <see cref="GoalChangedOn"/> is today.
    /// </summary>
    public Goal? GoalBeforeChange { get; set; }
    public decimal? RateBeforeChange { get; set; }
    public DateOnly? GoalChangedOnBefore { get; set; }
    public DateOnly? CutStartedOnBefore { get; set; }

    /// <summary>The protein aim in g per kg of reference weight; null is Auto, set by goal (SPEC 5.6).</summary>
    public decimal? ProteinGramsPerKg { get; set; }

    /// <summary>Whether Today shows an AI-written summary of the previous week (SPEC 6.5).</summary>
    public bool WeeklySummaryEnabled
    {
        get => HiddenFeatures.Enabled(HiddenFeatures.WeeklySummary);
        set => HiddenFeatures = HiddenFeatures.With(HiddenFeatures.WeeklySummary, value);
    }

    /// <summary>The weigh-in reminder (SPEC 5.15): whether, at what time on the user's clock and on which days.</summary>
    public bool WeighInReminder { get; set; }
    public TimeOnly WeighInReminderTime { get; set; } = Reminders.WeighInReminder.DefaultTime;
    public Reminders.WeekDays WeighInReminderDays { get; set; } = Reminders.WeekDays.All;

    /// <summary>The user's day the last weigh-in reminder went out.</summary>
    public DateOnly? WeighInRemindedOn { get; set; }

    /// <summary>Whether a phone that gets notifications also gets one when a rest ends while it is locked (SPEC 6.9).</summary>
    public bool RestAlerts { get; set; } = true;

    /// <summary>When the current cut started, for the diet break offer (SPEC 5.9); null when not cutting.</summary>
    public DateOnly? CutStartedOn { get; set; }

    /// <summary>The last day of a diet break at maintenance; null when there is none.</summary>
    public DateOnly? DietBreakUntil { get; set; }

    public DateOnly? LastDietBreakStartedOn { get; set; }
    public DateOnly? LastDietBreakEndedOn { get; set; }

    /// <summary>Cut check-ins are hidden through this day.</summary>
    public DateOnly? CutCheckDismissedUntil { get; set; }
    public decimal DefaultWeightIncrementKg { get; set; } = DefaultIncrementKg;
    public int DefaultWorkingSets { get; set; } = TemplateExercise.DefaultWorkingSets;
    public int DefaultRestSeconds { get; set; } = TemplateExercise.DefaultRestSeconds;

    /// <summary>Shows a field for how hard each set was (RPE) while training.</summary>
    public bool TrackRpe
    {
        get => HiddenFeatures.Enabled(HiddenFeatures.RateSets);
        set => HiddenFeatures = HiddenFeatures.With(HiddenFeatures.RateSets, value);
    }

    public EffortScale EffortScale { get; set; } = EffortScale.Rpe;

    /// <summary>
    /// Whether Today suggests workouts (SPEC 7). Off for people who don't train with the app; one in progress or finished
    /// today shows either way.
    /// </summary>
    public bool ShowWorkoutsOnToday
    {
        get => HiddenFeatures.Enabled(HiddenFeatures.Workouts);
        set => HiddenFeatures = HiddenFeatures.With(HiddenFeatures.Workouts, value);
    }

    public Theme Theme { get; set; } = Theme.Dark;
    public Language Language { get; set; } = Language.English;

    /// <summary>What's new entries up to this time have been dismissed.</summary>
    public DateTimeOffset? ChangelogSeenAt { get; set; }

    /// <summary>When the user finished or skipped the setup chat; null sends them to it (SPEC 6.4).</summary>
    public DateTimeOffset? OnboardedAt { get; set; }

    /// <summary>The plates the calculator offers by default: a common gym set.</summary>
    public static readonly decimal[] DefaultPlatesKg = [25m, 20m, 15m, 10m, 5m, 2.5m, 1.25m];

    /// <summary>Every plate Settings lets you tick.</summary>
    public static readonly decimal[] PlateChoicesKg = [25m, 20m, 15m, 10m, 5m, 2.5m, 2m, 1.25m, 1m, 0.5m];

    public decimal BarWeightKg { get; set; } = DefaultBarWeightKg;
    public List<decimal> PlatesKg { get; set; } = [.. DefaultPlatesKg];
}
