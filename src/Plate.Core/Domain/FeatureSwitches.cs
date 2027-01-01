using Plate.Core.Text;

namespace Plate.Core.Domain;

[Flags]
public enum HiddenFeatures
{
    None = 0,
    Workouts = 1,
    RateSets = 2,
    WeeklySummary = 4,
}

public record FeatureSwitch(HiddenFeatures Key, LocalText Group, LocalText Title, LocalText Description);

public static class FeatureSwitches
{
    public const HiddenFeatures Defaults = HiddenFeatures.RateSets;

    public static IReadOnlyList<FeatureSwitch> All { get; } =
    [
        new(HiddenFeatures.Workouts, new LocalText("Training"), new LocalText("Show workouts on Today"),
            new LocalText("Suggest the next workout. Active and finished workouts still appear.")),
        new(HiddenFeatures.RateSets, new LocalText("Training"), new LocalText("Rate sets (RPE)"),
            new LocalText("Show the effort field while logging sets.")),
        new(HiddenFeatures.WeeklySummary, new LocalText("Progress"), new LocalText("Weekly summary"),
            new LocalText("Show last week’s summary on Today.")),
    ];

    public static bool Enabled(this HiddenFeatures hidden, HiddenFeatures key) => (hidden & key) == 0;
    public static HiddenFeatures With(this HiddenFeatures hidden, HiddenFeatures key, bool enabled) =>
        enabled ? hidden & ~key : hidden | key;
}
