using FluentAssertions;
using Plate.Core.Domain;
using Plate.Core.Training;

namespace Plate.Core.Tests;

public class TemplateLengthTests
{
    [Fact]
    public void Every_starting_plan_keeps_the_length_it_had() =>
        StarterPlans.All.SelectMany(p => p.Templates).Select(StarterPlans.EstimatedMinutes).Should().Equal(41, 41, 54, 55, 46, 46, 45, 43);

    [Fact]
    public void Empty_fields_take_the_profiles_sets_and_rest()
    {
        var profile = new UserProfile { DefaultWorkingSets = 4, DefaultRestSeconds = 75 };
        var template = new WorkoutTemplate { Exercises = [new TemplateExercise { SortOrder = 1 }, new TemplateExercise { SortOrder = 2, WorkingSets = 2, RestSeconds = 15 }] };

        TemplateLength.Minutes(template, profile).Should().Be(10, "4 × (45 + 75) s and 2 × (45 + 15) s");
        TemplateLength.Minutes(new WorkoutTemplate(), profile).Should().Be(0);
    }

    [Fact]
    public void A_superset_rests_once_a_round_for_its_longest_rest()
    {
        TemplateLength.Minutes([new(3, 90, 1), new(3, 60, 1)]).Should().Be(9, "3 × (2 × 45 + 90) s");
        TemplateLength.Minutes([new(3, 90, 1), new(1, 120, 1)]).Should().Be(8, "210 s, then two rounds of 135 s alone");
        TemplateLength.Minutes([new(3, 90, 1), new(3, 60, 2)]).Should().Be(12, "two exercises that aren't together rest after every set");
    }

    [Fact]
    public void The_half_minute_rounds_up() => TemplateLength.Minutes([new(1, 45)]).Should().Be(2);
}
