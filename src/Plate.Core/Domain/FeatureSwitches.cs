using Plate.Core.Text;

namespace Plate.Core.Domain;

[Flags]
public enum HiddenFeatures
{
    None = 0,
    Workouts = 1,
    RateSets = 2,
    WeeklySummary = 4,
    DayNotes = 8,
    FitsLeft = 16,
    WarmupRamp = 32,
}

public record FeatureSwitch(HiddenFeatures Key, LocalText Group, LocalText Title, LocalText Description);

public static class FeatureSwitches
{
    public const HiddenFeatures Defaults = HiddenFeatures.RateSets;

    public static IReadOnlyList<FeatureSwitch> All { get; } =
    [
        new(HiddenFeatures.Workouts, new LocalText("Training"), new LocalText("Show workouts on Today"),
            new LocalText("Suggest the next workout. Active and finished workouts still appear.")),
        new(HiddenFeatures.RateSets, new LocalText("Training"), new LocalText("Rate your effort"),
            new LocalText("Show the effort field while logging sets.")),
        new(HiddenFeatures.WarmupRamp, new LocalText("Training"), new LocalText("Warm-up sets"),
            new LocalText("Warm-up fills in lighter sets that lead up to your working weight.")),
        new(HiddenFeatures.DayNotes, new LocalText("Food"), new LocalText("Day notes"),
            new LocalText("Add a note or mark a food day as incomplete.")),
        new(HiddenFeatures.FitsLeft, new LocalText("Food"), new LocalText("Food suggestions"),
            new LocalText("Suggest recent foods for the calories left today.")),
        new(HiddenFeatures.WeeklySummary, new LocalText("Progress"), new LocalText("Weekly summary"),
            new LocalText("Show last week’s summary on Today.")),
    ];

    public static bool Enabled(this HiddenFeatures hidden, HiddenFeatures key) => (hidden & key) == 0;
    public static HiddenFeatures With(this HiddenFeatures hidden, HiddenFeatures key, bool enabled) =>
        enabled ? hidden & ~key : hidden | key;
}
