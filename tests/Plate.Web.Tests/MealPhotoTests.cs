using System.Net;
using System.Net.Http.Headers;
using System.Text.Json.Nodes;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Plate.Core.Domain;
using Plate.Core.Nutrition;
using Plate.Web.Features.Counting;
using Plate.Web.Features.Feedback;
using Plate.Web.Integrations;

namespace Plate.Web.Tests;

/// <summary>Stands in for the meal photo model: answers with <see cref="Next"/> and keeps the note it was sent.</summary>
public sealed class FakeMealPhotoReader : IMealPhotoReader
{
    public static ParsedFoodItem Item(string en, string original, decimal grams, decimal? units = null) =>
        new(en, original, grams, FoodState.Cooked, null, null, new Per100g(165, 31, 0, 3.6m), Units: units, CountOf: units is null ? null : CountUnit.Piece);

    public FoodParseResult Next { get; set; } = new([Item("chicken breast", "пилешки гърди", 180), Item("boiled eggs", "варени яйца", 90, units: 2)], null, "test/photo");
    public bool Available { get; set; } = true;
    public string? LastNote { get; private set; }
    public LabelImage? LastPhoto { get; private set; }

    public Task<bool> IsAvailableAsync(CancellationToken ct) => Task.FromResult(Available);

    public Task<FoodParseResult> ReadAsync(LabelImage photo, string? note, CancellationToken ct)
    {
        (LastPhoto, LastNote) = (photo, note);
        return Task.FromResult(Next);
    }
}

/// <summary>A photo of a meal read into Check foods (SPEC 6.10).</summary>
public class MealPhotoTests(PostgresFixture fixture) : IClassFixture<PostgresFixture>
{
    private const string TypeTab = "/food/add?date=2026-10-05&meal=Lunch&tab=text";
    private static readonly byte[] Jpeg = UploadFixtures.Read("gps.jpg");

    private (AppFactory App, FakeMealPhotoReader Reader) NewApp(Dictionary<string, string?>? settings = null)
    {
        var reader = new FakeMealPhotoReader();
        return (new AppFactory(fixture, settings: settings, services: s => s.AddScoped<IMealPhotoReader>(_ => reader)), reader);
    }

    private static Task<HttpResponseMessage> SendAsync(HttpClient client, string token, byte[]? photo, string? note = null)
    {
        var form = new MultipartFormDataContent { { new StringContent("2026-10-05"), "date" }, { new StringContent("Lunch"), "meal" }, { new StringContent(note ?? ""), "note" } };
        if (photo is not null)
        {
            var file = new ByteArrayContent(photo);
            file.Headers.ContentType = new MediaTypeHeaderValue("image/jpeg");
            form.Add(file, "photo", "meal.jpg");
        }

        var request = new HttpRequestMessage(HttpMethod.Post, "/food/photo") { Content = form };
        request.Headers.Add("RequestVerificationToken", token);
        request.Headers.Add("HX-Request", "true");
        return client.SendAsync(request);
    }

    [Fact]
    public async Task The_photo_button_and_its_endpoint_are_there_only_while_a_model_is_on()
    {
        var (app, reader) = NewApp();
        await using var _ = app;
        var (client, _) = await app.SignedInClientAsync();
        var token = await AppFactory.TokenAsync(client, TypeTab);

        (await client.GetStringAsync(TypeTab)).Should().Contain("data-module=\"meal-photo\"").And.Contain("/js/photo.js");
        (await client.GetStringAsync("/food")).Should().Contain("Photograph the meal");

        reader.Available = false;
        (await client.GetStringAsync(TypeTab)).Should().NotContain("meal-photo");
        (await client.GetStringAsync("/food")).Should().NotContain("Photograph the meal");
        (await SendAsync(client, token, Jpeg)).StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task A_photo_becomes_a_review_that_saves_like_a_typed_meal()
    {
        var (app, reader) = NewApp();
        await using var _ = app;
        var (client, userId) = await app.SignedInUserAsync();
        var token = await AppFactory.TokenAsync(client, TypeTab);

        var response = await SendAsync(client, token, Jpeg, " half of it ");

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        reader.LastNote.Should().Be("half of it");
        reader.LastPhoto!.ContentType.Should().Be("image/jpeg");
        reader.LastPhoto.Bytes.Should().Equal(UploadFixtures.Read("clean.jpg"));
        var url = JsonNode.Parse(await response.Content.ReadAsStringAsync())!["url"]!.GetValue<string>();
        var html = WebUtility.HtmlDecode(await client.GetStringAsync(url));
        html.Should().Contain("On the photo").And.Contain("180 g пилешки гърди, 90 g варени яйца").And.NotContain("You wrote");

        await using var db = fixture.CreateContext(null);
        var run = await db.ParseRuns.IgnoreQueryFilters().SingleAsync(r => r.UserId == userId);
        (run.FromPhoto, run.AiModel, run.ConfirmedAt).Should().Be((true, "test/photo", null));
        var rows = FeedbackJson.Read<List<ResolvedRow>>(run.Resolved)!;
        rows[0].Grams.Should().Be(180);
        rows[0].AmountGuessed.Should().BeTrue("the review marks an amount judged by eye");
        rows[1].Grams.Should().Be(100, "two eggs weigh what the food's piece weight says");

        // Chicken that was turkey: corrected here, it says nothing about what a typed "пилешки гърди" means.
        var turkey = await db.FoodItems.Where(f => f.Name == "Turkey, whole, breast, meat only, cooked, roasted").Select(f => f.Id).SingleAsync();
        var fields = new Dictionary<string, string>
        {
            ["date"] = "2026-10-05", ["meal"] = "Lunch", ["parseRunId"] = run.Id.ToString(), ["requestId"] = Guid.NewGuid().ToString(), ["aiModel"] = "test/photo",
            ["items[0].Include"] = "true", ["items[0].Description"] = "Turkey", ["items[0].Grams"] = "180", ["items[0].FoodItemId"] = turkey.ToString(),
            ["items[0].Kcal"] = "147", ["items[0].Protein"] = "30", ["items[0].Carbs"] = "0", ["items[0].Fat"] = "2",
        };
        var before = await PhotoCountAsync(app);
        (await AppFactory.PostAsync(client, "/food/confirm", token, fields)).StatusCode.Should().Be(HttpStatusCode.Redirect);

        (await db.FoodLog.IgnoreQueryFilters().SingleAsync(e => e.UserId == userId)).Description.Should().Be("Turkey");
        (await db.UsualFoods.IgnoreQueryFilters().AnyAsync(u => u.UserId == userId)).Should().BeFalse("the names are the model's, not the user's");
        (await PhotoCountAsync(app) - before).Should().Be(1, "counted as a photo, not as typed text");
    }

    private async Task<long> PhotoCountAsync(AppFactory app)
    {
        await app.Services.GetRequiredService<DailyTotals>().FlushAsync(default);
        await using var db = fixture.CreateContext(null);
        return await db.DailyTotals.Where(t => t.Name == FoodFeatures.Photo).SumAsync(t => t.Count);
    }

    [Fact]
    public async Task What_cannot_be_read_says_so_and_nothing_is_logged()
    {
        var (app, reader) = NewApp();
        await using var _ = app;
        var (client, userId) = await app.SignedInUserAsync();
        var token = await AppFactory.TokenAsync(client, TypeTab);
        async Task<string> ErrorAsync(byte[]? photo)
        {
            var response = await SendAsync(client, token, photo);
            response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
            response.Content.Headers.ContentType!.MediaType.Should().Be("text/plain");
            return await response.Content.ReadAsStringAsync();
        }

        (await ErrorAsync(null)).Should().Contain("Attach a photo");
        (await ErrorAsync("not a picture"u8.ToArray())).Should().Contain("Attach a photo");
        (await ErrorAsync([.. Jpeg, .. new byte[MealPhotos.MaxBytes]])).Should().Contain("too large");
        reader.LastPhoto.Should().BeNull("nothing of that reached the model");

        reader.Next = new([], OpenRouterMealPhotoReader.NoFood, "test/photo");
        (await ErrorAsync(Jpeg)).Should().Contain("Couldn't find food in that photo");
        await using var db = fixture.CreateContext(null);
        (await db.FoodLog.IgnoreQueryFilters().AnyAsync(e => e.UserId == userId)).Should().BeFalse();
    }

    [Fact]
    public async Task Photos_have_a_limit_of_their_own()
    {
        var (app, _) = NewApp(new() { ["RateLimits:AiPhotoPerWindow"] = "1" });
        await using var __ = app;
        var (client, _) = await app.SignedInClientAsync();
        var token = await AppFactory.TokenAsync(client, TypeTab);

        (await SendAsync(client, token, Jpeg)).StatusCode.Should().Be(HttpStatusCode.OK);
        (await SendAsync(client, token, Jpeg)).StatusCode.Should().Be(HttpStatusCode.TooManyRequests);
    }

    [Fact]
    public async Task Photo_reads_have_their_own_accuracy_and_stay_out_of_the_parsers()
    {
        var model = "test/model-" + Guid.NewGuid().ToString("N")[..6];
        await using var s = new UserScope(fixture, await fixture.CreateUserAsync());
        s.Db.ParseRuns.Add(new ParseRun { UserId = s.UserId, CreatedAt = DateTimeOffset.UtcNow, Text = "x", AiModel = model, FromPhoto = true, ConfirmedAt = DateTimeOffset.UtcNow });
        await s.Db.SaveChangesAsync();
        var report = new ModelAccuracyReport(s.Db, TimeProvider.System);

        (await report.ForAsync(AiTask.Photo, default)).Should().ContainKey(model);
        (await report.ForAsync(AiTask.Parser, default)).Should().NotContainKey(model);
    }

    [Fact]
    public async Task An_amount_put_right_on_a_photo_counts_as_a_guess_unless_the_note_gave_it()
    {
        await using var s = new UserScope(fixture, await fixture.CreateUserAsync());
        var since = DateTimeOffset.UtcNow.AddSeconds(-1);
        foreach (var stated in new[] { false, true })
        {
            var item = FakeMealPhotoReader.Item("chicken breast", "пилешки гърди", 180) with { AmountGiven = true, GramsStated = stated };
            s.Db.ParseRuns.Add(new ParseRun
            {
                UserId = s.UserId, CreatedAt = DateTimeOffset.UtcNow, ConfirmedAt = DateTimeOffset.UtcNow, Text = "x", AiModel = "test/photo", FromPhoto = true,
                Corrections = ParseCorrection.GramsChanged,
                Parsed = FeedbackJson.Write(new[] { item }),
                Resolved = FeedbackJson.Write(new[] { new ResolvedRow("chicken breast", 180, item.Estimated, null, null, Plate.Web.Features.Food.Confidence.Low, [], null, null) }),
                Saved = FeedbackJson.Write(new[] { new SavedRow(true, "chicken breast", 120, item.Estimated, null, ParseCorrection.GramsChanged) }),
            });
        }

        await s.Db.SaveChangesAsync();
        var admin = new FeedbackAdmin(s.Db, TimeProvider.System, new Plate.Web.Features.Admin.AdminAuditLog(s.Db, new Microsoft.AspNetCore.Http.HttpContextAccessor(), TimeProvider.System));
        var breakdown = (await admin.DigestAsync(since, default)).ParseBreakdown!;
        (breakdown.GuessedAmountFixed, breakdown.StatedAmountFixed).Should().Be((1, 1));
    }

    // --- The model call ---

    private static string Answer(string items) => StubOpenRouter.Completion($$"""{"items":[{{items}}]}""");

    private const string Rice = """
        {"nameEn":"white rice","nameOriginal":"ориз","grams":150,"amountGiven":false,"gramsStated":false,"count":null,"countUnit":null,"state":"cooked","preparation":null,
         "assumption":null,"liquid":false,"kcalPer100g":130,"proteinPer100g":2.7,"carbsPer100g":28,"fatPer100g":0.3,"fiberPer100g":null,"saturatedFatPer100g":null}
        """;

    [Fact]
    public async Task The_photo_and_the_note_are_sent_and_the_amounts_seen_count_as_given()
    {
        var stub = new StubOpenRouter(completion: Answer(Rice));

        var result = await stub.MealPhoto().ReadAsync(new LabelImage(Jpeg, "image/jpeg"), "only half", "key", "google/gemini-helium", default);

        var item = result.Items.Should().ContainSingle().Subject;
        (item.NameOriginal, item.Grams, item.AmountGiven, item.GramsStated).Should().Be(("ориз", 150m, true, false));
        var content = stub.SentBody!["messages"]![1]!["content"]!.AsArray();
        content[0]!["text"]!.GetValue<string>().Should().Contain("only half");
        content[1]!["image_url"]!["url"]!.GetValue<string>().Should().Be("data:image/jpeg;base64," + Convert.ToBase64String(Jpeg));
    }

    [Fact]
    public async Task No_food_and_no_answer_are_told_apart()
    {
        var none = new StubOpenRouter(completion: Answer(""));
        (await none.MealPhoto().ReadAsync(new LabelImage(Jpeg, "image/jpeg"), null, "key", "m", default)).Error.Should().Be(OpenRouterMealPhotoReader.NoFood);
        (await none.MealPhoto().TestAsync("key", "m", default)).Should().BeNull("the model took the photo and answered in shape");

        var broken = new StubOpenRouter(completion: StubOpenRouter.Completion("sorry"));
        (await broken.MealPhoto().ReadAsync(new LabelImage(Jpeg, "image/jpeg"), null, "key", "m", default)).Error.Should().Be(OpenRouterMealPhotoReader.Unreadable);
        (await broken.MealPhoto().TestAsync("key", "m", default)).Should().NotBeNull();

        var down = new StubOpenRouter(HttpStatusCode.BadGateway);
        (await down.MealPhoto().ReadAsync(new LabelImage(Jpeg, "image/jpeg"), null, "key", "m", default)).Error.Should().Be(OpenRouterMealPhotoReader.Unreadable);
        down.Calls.Should().Be(2, "one retry");
    }
}
