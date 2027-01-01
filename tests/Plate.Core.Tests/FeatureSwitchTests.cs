using FluentAssertions;
using Plate.Core.Domain;

namespace Plate.Core.Tests;

public class FeatureSwitchTests
{
    [Fact]
    public void New_accounts_start_with_only_effort_hidden_and_each_choice_is_independent()
    {
        var profile = new UserProfile();
        profile.HiddenFeatures.Should().Be(HiddenFeatures.RateSets);
        foreach (var feature in FeatureSwitches.All)
        {
            var changed = profile.HiddenFeatures.With(feature.Key, !profile.HiddenFeatures.Enabled(feature.Key));
            (changed ^ profile.HiddenFeatures).Should().Be(feature.Key);
        }
    }
}
