using FluentAssertions;
using Plate.Core.Training;
using Xunit;

namespace Plate.Core.Tests;

public class StarterPlansTests
{
    [Fact]
    public void Recommend_picks_two_day_plan_at_65_and_over()
    {
        StarterPlans.Recommend(birthYear: 1961, currentYear: 2026).Id.Should().Be(StarterPlans.FullBody2Id);
        StarterPlans.Recommend(birthYear: 1954, currentYear: 2026).Id.Should().Be(StarterPlans.FullBody2Id);
    }

    [Fact]
    public void Recommend_picks_three_day_plan_under_65_or_without_birth_year()
    {
        StarterPlans.Recommend(birthYear: 1962, currentYear: 2026).Id.Should().Be(StarterPlans.FullBody3Id);
        StarterPlans.Recommend(birthYear: 1995, currentYear: 2026).Id.Should().Be(StarterPlans.FullBody3Id);
        StarterPlans.Recommend(birthYear: null, currentYear: 2026).Id.Should().Be(StarterPlans.FullBody3Id);
    }

    [Fact]
    public void Find_returns_each_plan_and_null_for_unknown()
    {
        foreach (var plan in StarterPlans.All)
        {
            StarterPlans.Find(plan.Id).Should().BeSameAs(plan);
        }

        StarterPlans.Find("nonexistent").Should().BeNull();
        StarterPlans.Find(null).Should().BeNull();
        StarterPlans.Find("").Should().BeNull();
    }

    [Fact]
    public void Every_template_is_estimated_between_40_and_75_minutes()
    {
        foreach (var plan in StarterPlans.All)
        {
            plan.Templates.Should().NotBeEmpty();
            foreach (var template in plan.Templates)
            {
                var minutes = StarterPlans.EstimatedMinutes(template);
                minutes.Should().BeInRange(40, 75, $"{plan.Id} / {template.Name} should stay in a 40-75 min session window");
            }

            var (min, max) = StarterPlans.EstimatedMinutesRange(plan);
            min.Should().BeGreaterThanOrEqualTo(40);
            max.Should().BeLessThanOrEqualTo(75);
            min.Should().BeLessThanOrEqualTo(max);
        }
    }

    [Fact]
    public void Every_exercise_has_sensible_sets_reps_and_rest()
    {
        StarterPlans.All.Select(p => p.Id).Should().OnlyHaveUniqueItems();

        foreach (var plan in StarterPlans.All)
        {
            plan.DaysPerWeek.Should().BeInRange(2, 4);
            plan.Templates.Select(t => t.Name).Should().OnlyHaveUniqueItems();

            foreach (var template in plan.Templates)
            {
                template.Exercises.Should().NotBeEmpty();
                template.Exercises.Select(e => e.ExerciseName).Should().OnlyHaveUniqueItems();

                foreach (var ex in template.Exercises)
                {
                    ex.ExerciseName.Should().NotBeNullOrWhiteSpace();
                    ex.WorkingSets.Should().BeInRange(1, 6);
                    ex.RepMin.Should().BeGreaterThan(0);
                    ex.RepMax.Should().BeGreaterThanOrEqualTo(ex.RepMin);
                    ex.RestSeconds.Should().BeInRange(30, 300);
                }
            }
        }
    }
}
