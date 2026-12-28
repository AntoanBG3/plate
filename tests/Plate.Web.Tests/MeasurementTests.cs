using System.Net;
using System.Text.RegularExpressions;
using FluentAssertions;
using Plate.Core.Domain;
using Plate.Core.Time;
using Plate.Web.Features;
using Plate.Web.Features.Body;
using Microsoft.EntityFrameworkCore;

namespace Plate.Web.Tests;

/// <summary>The history of measurements (SPEC 7, Measurements): the rules in the service, then the pages.</summary>
public class MeasurementTests(PostgresFixture fixture) : IDisposable, IClassFixture<PostgresFixture>
{
    private readonly AppFactory app = new(fixture);

    public void Dispose() => app.Dispose();

    private static DateOnly Today => UserClock.Today(DateTimeOffset.UtcNow, UserProfile.DefaultTimeZoneId);

    private async Task<UserScope> UserAsync() => new(fixture, await fixture.CreateUserAsync());

    private static MeasurementInput Input(DateOnly? date, decimal? weightKg, decimal? waistCm = null) => new(date, weightKg, waistCm);

    private static async Task<List<(DateOnly Date, decimal WeightKg, decimal? WaistCm)>> StoredAsync(UserScope s) =>
        (await s.Db.Bodyweights.AsNoTracking().OrderBy(m => m.Date).ToListAsync()).Select(m => (m.Date, m.WeightKg, m.WaistCm)).ToList();

    [Fact]
    public async Task A_double_tap_on_the_days_first_weight_keeps_the_second()
    {
        await using var s = await UserAsync();
        await using var again = new UserScope(fixture, s.UserId);
        // The first tap's row is stored but not committed: the second doesn't see it, and waits on the index for it.
        await using var first = await s.Db.Database.BeginTransactionAsync();
        await s.Bodyweights.SetAsync(Today, 80, default);
        var second = again.Bodyweights.SetAsync(Today, 80.4m, default);
        await fixture.WaitForLockAsync();
        await first.CommitAsync();
        await second;

        (await StoredAsync(again)).Should().ContainSingle().Which.WeightKg.Should().Be(80.4m);
    }

    [Fact]
    public async Task A_measurement_is_added_changed_moved_to_another_day_and_deleted()
    {
        await using var s = await UserAsync();
        var kept = await s.Measurements.AddAsync(Input(Today, 81), default);
        var m = await s.Measurements.AddAsync(Input(Today.AddDays(-3), 82.345m, 88.46m), default);
        (await StoredAsync(s)).Should().Equal((Today.AddDays(-3), 82.34m, 88.5m), (Today, 81m, null));

        await s.Measurements.UpdateAsync(m.Id, Input(Today.AddDays(-3), 82, 88), default);
        await s.Measurements.UpdateAsync(m.Id, Input(Today.AddDays(-4), 82, null), default);
        (await StoredAsync(s)).Should().Equal([(Today.AddDays(-4), 82m, null), (Today, 81m, null)], "an emptied waist is removed");

        await s.Measurements.DeleteAsync(m.Id, default);
        (await StoredAsync(s)).Should().Equal((Today, 81m, null));
        await s.Invoking(x => x.Measurements.DeleteAsync(m.Id, default)).Should().ThrowAsync<NotFoundException>();
        (await s.Measurements.GetAsync(kept.Id, default)).WeightKg.Should().Be(81);
    }

    [Fact]
    public async Task A_day_that_already_has_a_measurement_is_refused_and_keeps_it()
    {
        await using var s = await UserAsync();
        var first = await s.Measurements.AddAsync(Input(Today.AddDays(-1), 82, 88), default);
        var second = await s.Measurements.AddAsync(Input(Today, 81), default);

        await s.Invoking(x => x.Measurements.AddAsync(Input(first.Date, 70), default)).Should().ThrowAsync<ValidationException>().WithMessage("This day already has*");
        await s.Invoking(x => x.Measurements.UpdateAsync(second.Id, Input(first.Date, 81), default)).Should().ThrowAsync<ValidationException>().WithMessage("This day already has*");

        (await StoredAsync(s)).Should().Equal((Today.AddDays(-1), 82m, 88m), (Today, 81m, null));
    }

    [Fact]
    public async Task Of_two_measurements_saved_for_a_day_at_once_one_is_kept()
    {
        var userId = await fixture.CreateUserAsync();
        async Task<bool> AddAsync(decimal weightKg)
        {
            await using var s = new UserScope(fixture, userId);
            try
            {
                await s.Measurements.AddAsync(Input(Today, weightKg), default);
                return true;
            }
            catch (ValidationException)
            {
                return false;
            }
        }

        var saved = await Task.WhenAll(Enumerable.Range(0, 8).Select(i => AddAsync(80 + i)));

        saved.Should().ContainSingle(ok => ok, "the others are told the day is taken, not shown an error page");
        await using var check = new UserScope(fixture, userId);
        (await StoredAsync(check)).Should().ContainSingle();
    }

    public static TheoryData<int?, double?, double?, string> Refused => new()
    {
        { null, 80, null, "Enter a date." },
        { 0, null, 88, "Enter a weight." },
        { 1, 80, null, "Choose a day between 1 January 2000 and today." },
        { -20000, 80, null, "Choose a day between 1 January 2000 and today." },
        { 0, 29.9, null, "Weight must be between 30 and 300 kg." },
        { 0, 80, 251, "Waist must be between 40 and 250 cm." },
    };

    [Theory]
    [MemberData(nameof(Refused))]
    public async Task What_cannot_be_a_measurement_is_refused(int? daysFromToday, double? weightKg, double? waistCm, string error)
    {
        await using var s = await UserAsync();
        var input = Input(daysFromToday is { } days ? Today.AddDays(days) : null, (decimal?)weightKg, (decimal?)waistCm);

        await s.Invoking(x => x.Measurements.AddAsync(input, default)).Should().ThrowAsync<ValidationException>().WithMessage(error);

        (await StoredAsync(s)).Should().BeEmpty();
    }

    [Fact]
    public async Task The_weight_field_on_Today_leaves_the_waist_alone()
    {
        await using var s = await UserAsync();
        await s.Measurements.AddAsync(Input(Today, 82, 88), default);

        await s.Bodyweights.SetAsync(Today, 81.5m, default);

        (await StoredAsync(s)).Should().Equal((Today, 81.5m, 88m));
    }

    [Fact]
    public async Task A_new_measurement_starts_at_the_last_day_without_one()
    {
        await using var s = await UserAsync();
        (await s.Measurements.FreeDayAsync(default)).Should().Be(Today);

        await s.Bodyweights.SetAsync(Today, 81, default);
        await s.Bodyweights.SetAsync(Today.AddDays(-1), 81, default);
        await s.Bodyweights.SetAsync(Today.AddDays(-3), 81, default);

        (await s.Measurements.FreeDayAsync(default)).Should().Be(Today.AddDays(-2));
    }

    private static async Task<string> PageAsync(HttpClient client, string path) => WebUtility.HtmlDecode(await client.GetStringAsync(path));

    [Fact]
    public async Task The_history_is_newest_first_with_a_link_to_older_ones()
    {
        var (client, email) = await app.SignedInClientAsync();
        await using var db = fixture.CreateContext(null);
        var userId = await db.Users.Where(u => u.Email == email).Select(u => u.Id).SingleAsync();
        // Each weighs 0.1 kg more than the day after it, so the weights on a page show its order.
        db.Bodyweights.AddRange(Enumerable.Range(0, MeasurementService.PageSize + 2)
            .Select(i => new BodyweightEntry { UserId = userId, Date = Today.AddDays(-i), WeightKg = 80 + i * 0.1m }));
        await db.SaveChangesAsync();
        async Task<(List<string> Weights, string Older)> ReadAsync(string path)
        {
            var html = await PageAsync(client, path);
            return (Regex.Matches(html, @"row-value num"">([\d.]+) kg").Select(m => m.Groups[1].Value).ToList(),
                Regex.Match(html, "href=\"(/progress/measurements\\?before=[^\"]+)\"").Groups[1].Value);
        }

        var first = await ReadAsync("/progress/measurements");
        first.Weights.Should().HaveCount(MeasurementService.PageSize).And.StartWith(["80.0", "80.1", "80.2"]).And.EndWith("89.9");
        first.Older.Should().Be($"/progress/measurements?before={Today.AddDays(1 - MeasurementService.PageSize):yyyy-MM-dd}");

        var second = await ReadAsync(first.Older);
        second.Weights.Should().Equal("90.0", "90.1");
        second.Older.Should().BeEmpty();
    }

    [Fact]
    public async Task The_pages_add_show_change_and_delete_a_measurement()
    {
        var (client, _) = await app.SignedInClientAsync();
        var token = await AppFactory.TokenAsync(client, "/progress/measurements/new");
        Task<HttpResponseMessage> PostAsync(string path, DateOnly date, string weight, string waist) =>
            AppFactory.PostAsync(client, path, token, new() { ["date"] = date.ToString("yyyy-MM-dd"), ["weightKg"] = weight, ["waistCm"] = waist });

        (await PageAsync(client, "/progress")).Should().Contain("href=\"/progress/measurements\"");
        (await PageAsync(client, "/today")).Should().Contain("href=\"/progress/measurements\"");
        (await PageAsync(client, "/progress/measurements")).Should().Contain("No measurements yet");
        (await PageAsync(client, "/progress/measurements/new")).Should().Contain($"value=\"{Today:yyyy-MM-dd}\"").And.Contain($"max=\"{Today:yyyy-MM-dd}\"");

        AppFactory.IsRedirectTo(await PostAsync("/progress/measurements", Today.AddDays(-1), "82,5", "88,5"), "/progress/measurements").Should().BeTrue();
        var list = await PageAsync(client, "/progress/measurements");
        list.Should().Contain("Measurement saved.").And.Contain("82.5 kg").And.Contain("Waist 88.5 cm");
        var measurement = Regex.Match(list, "href=\"(/progress/measurements/\\d+)\"").Groups[1].Value;
        (await PageAsync(client, measurement)).Should().Contain($"value=\"{Today.AddDays(-1):yyyy-MM-dd}\"").And.Contain("value=\"82.5\"").And.Contain("value=\"88.5\"");

        var refused = await PostAsync("/progress/measurements", Today.AddDays(-1), "70", "");
        refused.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await refused.Content.ReadAsStringAsync()).Should().Be("This day already has a measurement. Open it from the list to change it.");

        await PostAsync(measurement, Today, "82", "");
        (await PageAsync(client, "/progress/measurements")).Should().Contain("82 kg").And.NotContain("Waist");
        (await PageAsync(client, "/today")).Should().Contain("Logged today: 82 kg");
        (await PageAsync(client, "/progress/measurements/new")).Should().Contain("Today is already measured").And.Contain($"href=\"{measurement}\"").And.Contain($"value=\"{Today.AddDays(-1):yyyy-MM-dd}\"");

        AppFactory.IsRedirectTo(await AppFactory.PostAsync(client, $"{measurement}/delete", token), "/progress/measurements").Should().BeTrue();
        (await PageAsync(client, "/progress/measurements")).Should().Contain("Measurement deleted.").And.Contain("No measurements yet");
        (await client.GetAsync(measurement)).StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task A_weight_from_before_a_long_gap_is_not_a_change_of_this_week_or_range()
    {
        var (client, email) = await app.SignedInClientAsync();
        await using var find = fixture.CreateContext(null);
        await using var s = new UserScope(fixture, await find.Users.Where(u => u.Email == email).Select(u => u.Id).SingleAsync());
        await s.Measurements.AddAsync(Input(Today.AddDays(-60), 95), default);
        await s.Measurements.AddAsync(Input(Today, 80), default);
        async Task<(string Today, string Progress)> PagesAsync() =>
            (await client.GetStringAsync("/today"), await client.GetStringAsync("/progress?range=all"));

        var (today, progress) = await PagesAsync();
        today.Should().Contain("Trend weight").And.NotContain("kg this week");
        progress.Should().Contain("data-trend-change").And.NotContain("kg over this range");

        await s.Measurements.AddAsync(Input(Today.AddDays(-10), 81), default);
        (await PagesAsync()).Today.Should().Contain("0.1 kg this week", "from 81 the trend moves by a tenth of the kilogram lost");
    }
}
