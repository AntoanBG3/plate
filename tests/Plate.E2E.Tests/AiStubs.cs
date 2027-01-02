using Plate.Core.Domain;
using Plate.Core.Nutrition;
using Plate.Core.Onboarding;
using Plate.Core.Summary;
using Plate.Web.Features.Feedback;

namespace Plate.E2E.Tests;

/// <summary>
/// Stand-ins for the OpenRouter models on the fixture's second app (E2EFixture.AiBaseUrl), so the pages that only
/// show with a key (the setup chat, the weekly summary, AI parsing) can be driven in the browser.
/// </summary>
public sealed class StubFoodParser : IFoodParser
{
    // One food the database has and one it can't have, so the confirmation shows a match and an AI estimate.
    public Task<FoodParseResult> ParseAsync(string text, CancellationToken ct) => Task.FromResult(new FoodParseResult(
    [
        new ParsedFoodItem("Banana", "banana", 120, FoodState.Raw, null, null, new Per100g(89, 1.1m, 23, 0.3m)),
        new ParsedFoodItem("Zorblax qwimbly", "zorblax qwimbly", 300, FoodState.NotApplicable, null, null, new Per100g(110, 6, 14, 3)),
    ], null, "test/parser"));
}

/// <summary>Reads any saved meal again as another food, after a moment, so the page is seen waiting for it.</summary>
public sealed class StubParseEvaluator : IParseEvaluator
{
    public async Task<EvalReport> RunAsync(EvalRequest request, Action<EvalCaseResult, int, int>? onCase, CancellationToken ct)
    {
        await Task.Delay(500, ct);
        var result = new EvalCaseResult(request.RunId ?? 0, "x", new AgreementResult(1, 0, 1, 0), 0, null,
            [new EvalFresh("Пилешко филе", 200, 3, "Chicken, broilers or fryers, breast, meat only, cooked, roasted")],
            [new EvalFresh("Пилешко филе", 180, 2, "Chicken, broiler or fryers, breast, skinless, boneless, meat only, cooked, braised")]);
        return new EvalReport("somebody/a-model-with-a-rather-long-name-2026", "google/gemini-decision-2", result.Score, 0, [result]);
    }
}

/// <summary>Names every matched food the way a model would shorten a USDA name: "Bananas, raw" is "Banana", raw.</summary>
public sealed class StubFoodNamer : IFoodNamer
{
    public Task<IReadOnlyList<FoodName?>?> NameAsync(IReadOnlyList<NameRequest> items, CancellationToken ct) =>
        Task.FromResult<IReadOnlyList<FoodName?>?>(items.Select(i => (FoodName?)new FoodName(i.DatabaseName.Split(',')[0].TrimEnd('s'), "raw")).ToList());
}

/// <summary>Refines unmatched foods asynchronously on Check foods.</summary>
public sealed class StubFoodEstimator : IFoodEstimator
{
    public Task<FoodEstimates?> EstimateAsync(string text, IReadOnlyList<EstimateRequest> items, CancellationToken ct) =>
        Task.FromResult<FoodEstimates?>(new FoodEstimates(items.Select(_ => (Per100g?)new Per100g(240, 14, 20, 11, 2, 3.5m)).ToList(), "test/estimator"));
}

/// <summary>Learns everything from the first message, as a chatty model would from "I'm a 30-year-old man...".</summary>
public sealed class StubOnboardingAssistant : IOnboardingAssistant
{
    public Task<bool> IsAvailableAsync(CancellationToken ct) => Task.FromResult(true);

    public Task<OnboardingTurn> NextAsync(OnboardingContext context, CancellationToken ct) => Task.FromResult(new OnboardingTurn(
        "Thanks, that's everything I need. Check the card below and save.",
        new OnboardingFields(Sex: Sex.Male, BirthYear: 1996, HeightCm: 180, WeightKg: 80, ActivityLevel: ActivityLevel.LowActive, Goal: Goal.Maintain),
        ["Looks right"], null, "test/onboarding"));
}

public sealed class StubWeeklySummaryWriter : IWeeklySummaryWriter
{
    public Task<bool> IsAvailableAsync(CancellationToken ct) => Task.FromResult(true);

    public Task<WeeklySummaryResult> WriteAsync(WeekFacts facts, bool bulgarian, CancellationToken ct) => Task.FromResult(new WeeklySummaryResult(
        new WeeklySummaryText($"You weighed in {facts.WeighIns} times last week.", ["Weigh in every morning."], "Nice steady week."), "test/summary", null));
}

/// <summary>
/// Reads every photo as a carton of ayran. A form posted with the name "slow" answers late (the second-photo test), and
/// one named "no label" finds no nutrition table (the failed-read test). A second or third photo stands for the front of
/// the pack: it adds the brand, a 250 g serving and another category.
/// </summary>
public sealed class StubLabelReader(Microsoft.AspNetCore.Http.IHttpContextAccessor http) : ILabelReader
{
    public Task<bool> IsAvailableAsync(CancellationToken ct) => Task.FromResult(true);

    public async Task<LabelReadResult> ReadAsync(IReadOnlyList<LabelImage> images, CancellationToken ct)
    {
        var name = http.HttpContext?.Request.Form["name"].ToString();
        if (name == "no label")
        {
            return new(new LabelReading(false, null, null, LabelBasis.Per100g, null, null, null, null, null, null, null, null), "{}", null, "test/label");
        }

        var slow = name == "slow";
        if (slow)
        {
            await Task.Delay(1500, ct);
        }

        var more = images.Count > 1;
        return new(new LabelReading(true, slow ? "Slow ayran" : more ? "Айрян Верея" : "Айрян", more ? "Верея" : null, LabelBasis.Per100ml,
            more ? 250 : null, 38, 159, 1.8m, 2.6m, 2.2m, 1.4m, null,
            more ? Plate.Core.Domain.FoodCategory.Drinks : Plate.Core.Domain.FoodCategory.DairyAndEggs), "{}", null, "test/label");
    }
}

/// <summary>Hears every recording the server accepts as the same words, with how long it was, for the voice input test.</summary>
public sealed class StubTranscriber : Plate.Core.Speech.ISpeechTranscriber
{
    public Task<bool> IsAvailableAsync(CancellationToken ct) => Task.FromResult(true);

    public Task<Plate.Core.Speech.TranscriptionResult> TranscribeAsync(Plate.Core.Speech.SpeechClip clip, CancellationToken ct) =>
        Task.FromResult(new Plate.Core.Speech.TranscriptionResult(
            $"200 g chicken breast ({clip.Duration.TotalSeconds.ToString("0", System.Globalization.CultureInfo.InvariantCulture)} s)", null, "test/transcriber"));
}

/// <summary>Sees a banana on every photo, except on one for the snacks: that one takes a while and has no food on it.</summary>
public sealed class StubMealPhotoReader(Microsoft.AspNetCore.Http.IHttpContextAccessor http) : IMealPhotoReader
{
    public Task<bool> IsAvailableAsync(CancellationToken ct) => Task.FromResult(true);

    public async Task<FoodParseResult> ReadAsync(LabelImage photo, string? note, CancellationToken ct)
    {
        if (http.HttpContext?.Request.Form["meal"].ToString() == "Snack")
        {
            await Task.Delay(1500, ct);
            return new FoodParseResult([], null, "test/photo");
        }

        return new FoodParseResult([new ParsedFoodItem("Banana", "банан", 120, FoodState.Raw, null, null, new Per100g(89, 1.1m, 23, 0.3m))], null, "test/photo");
    }
}
