using FluentAssertions;

namespace Plate.E2E.Tests;

/// <summary>The loaded bar in the Plates sheet (SPEC 7).</summary>
public class BarbellTests(E2EFixture app) : IClassFixture<E2EFixture>
{
    private sealed record Plate(string Kg, double Left, double Right, double Height);

    [Theory]
    [InlineData(E2EFixture.Chromium, 320)]
    [InlineData(E2EFixture.WebKit, 390)]
    public async Task Both_sides_mirror_each_other_and_plates_are_sized_by_weight(string browser, int width)
    {
        await using var phone = await app.SignedInPhoneAsync(browser, width: width);
        await phone.StartSessionAsync(await phone.CreateTemplateAsync(app, "Legs", "Squat"));
        var page = phone.Page;
        await page.Locator("[data-sheet-open=plates-sheet]").TapAsync();
        await page.Locator("[data-plates-empty]").WaitForAsync();
        await phone.AnimationsDoneAsync("#plates-sheet .sheet-panel"); // htmx listens to the field by then

        async Task<(List<Plate> Left, List<Plate> Right, double From, double To)> LoadAsync(string kg)
        {
            await page.Locator("#plates-weight").FillAsync(kg);
            await page.Locator($".plates-result [data-total='{kg}']").WaitForAsync();
            async Task<List<Plate>> Side(string side)
            {
                var plates = await page.EvaluateAsync<System.Text.Json.JsonElement>(
                    "side => [...document.querySelectorAll(`.barbell-side.is-${side} .plate`)].map(p => { const r = p.getBoundingClientRect(); return { kg: p.dataset.plate, left: r.left, right: r.right, height: r.height }; })", side);
                return [.. plates.EnumerateArray().Select(p => new Plate(p.GetProperty("kg").GetString()!, p.GetProperty("left").GetDouble(), p.GetProperty("right").GetDouble(), p.GetProperty("height").GetDouble()))];
            }
            var bar = await Phone.BoxAsync(page.Locator(".barbell"));
            return (await Side("left"), await Side("right"), bar.X, bar.X + bar.Width);
        }

        var (left, right, from, to) = await LoadAsync("112.5"); // 25 + 20 + 1.25
        right.Select(p => p.Kg).Should().Equal("25", "20", "1.25");
        right.Select(p => p.Left).Should().BeInAscendingOrder("the heaviest is innermost");
        left.Select(p => p.Kg).Should().Equal("25", "20", "1.25");
        foreach (var (l, r) in left.Zip(right)) (l.Left - from).Should().BeApproximately(to - r.Right, 1);
        (right[1].Height / right[0].Height).Should().BeApproximately(Math.Sqrt(20 / 25d), 0.02);
        (right[2].Height / right[0].Height).Should().BeApproximately(Math.Sqrt(1.25 / 25), 0.02);

        (left, right, from, to) = await LoadAsync("500");
        left.Should().HaveCount(10);
        left.Min(p => p.Left).Should().BeGreaterThan(from);
        right.Max(p => p.Right).Should().BeLessThan(to);
        left.Max(p => p.Right).Should().BeLessThan(right.Min(p => p.Left));
    }
}
