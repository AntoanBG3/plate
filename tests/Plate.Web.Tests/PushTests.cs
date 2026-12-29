using System.Buffers.Text;
using System.Collections.Concurrent;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using FluentAssertions;
using Plate.Core.Domain;
using Plate.Core.Reminders;
using Plate.Core.Time;
using Plate.Web.Data;
using Plate.Web.Features.Localization;
using Plate.Web.Features.Push;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace Plate.Web.Tests;

/// <summary>Notifications (SPEC 6.9): the encryption, who gets them, the weigh-in reminder and the rest alert.</summary>
public class PushTests : IClassFixture<PostgresFixture>, IDisposable
{
    private readonly PostgresFixture fixture;
    private readonly PushService service = new();
    private readonly AppFactory app;

    public PushTests(PostgresFixture fixture)
    {
        this.fixture = fixture;
        app = new AppFactory(fixture, services: s => s.AddHttpClient(PushSender.HttpClientName).ConfigurePrimaryHttpMessageHandler(() => service));
    }

    public void Dispose() => app.Dispose();

    /// <summary>Stands in for every push service: keeps what it is sent and answers as told.</summary>
    private sealed class PushService : HttpMessageHandler
    {
        public ConcurrentQueue<(HttpRequestMessage Request, byte[] Body)> Sent { get; } = new();
        public HttpStatusCode Answer { get; set; } = HttpStatusCode.Created;

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Sent.Enqueue((request, await request.Content!.ReadAsByteArrayAsync(ct)));
            return new HttpResponseMessage(Answer) { Content = new StringContent("") };
        }

        protected override void Dispose(bool disposing)
        {
            // The client factory disposes its handlers; this one is asked after that.
        }
    }

    /// <summary>A browser's side of a subscription, which alone can read what is sent to it.</summary>
    private sealed class Browser
    {
        private readonly ECDiffieHellman key = ECDiffieHellman.Create(ECCurve.NamedCurves.nistP256);
        private readonly byte[] secret = RandomNumberGenerator.GetBytes(16);

        public string Endpoint { get; } = $"https://web.push.apple.com/{Guid.NewGuid():N}";
        public string P256dh => Base64Url.EncodeToString(Point(key.ExportParameters(false)));
        public string Auth => Base64Url.EncodeToString(secret);

        public Dictionary<string, string> Fields => new() { ["endpoint"] = Endpoint, ["p256dh"] = P256dh, ["auth"] = Auth };

        public Dictionary<string, string> Read(byte[] message)
        {
            var (salt, sender, sealedText) = (message[..16], message[21..86], message[86..]);
            using var other = ECDiffieHellman.Create(new ECParameters { Curve = ECCurve.NamedCurves.nistP256, Q = new ECPoint { X = sender[1..33], Y = sender[33..] } });
            byte[] info = [.. "WebPush: info\0"u8, .. Point(key.ExportParameters(false)), .. sender];
            var shared = HKDF.DeriveKey(HashAlgorithmName.SHA256, key.DeriveRawSecretAgreement(other.PublicKey), 32, secret, info);
            using var aes = new AesGcm(HKDF.DeriveKey(HashAlgorithmName.SHA256, shared, 16, salt, "Content-Encoding: aes128gcm\0"u8.ToArray()), 16);
            var text = new byte[sealedText.Length - 16];
            aes.Decrypt(HKDF.DeriveKey(HashAlgorithmName.SHA256, shared, 12, salt, "Content-Encoding: nonce\0"u8.ToArray()), sealedText[..^16], sealedText[^16..], text);
            text[^1].Should().Be(2, "the only record is the last");
            return JsonSerializer.Deserialize<Dictionary<string, string>>(text[..^1])!;
        }

        private static byte[] Point(ECParameters p) => [4, .. p.Q.X!, .. p.Q.Y!];
    }

    private sealed class Clock(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = now;

        public override DateTimeOffset GetUtcNow() => Now;
    }

    private static async Task<HttpResponseMessage> PostAsync(HttpClient client, string path, Dictionary<string, string> fields) =>
        await AppFactory.PostAsync(client, path, await AppFactory.TokenAsync(client, "/settings/notifications"), fields);

    private async Task<(HttpClient Client, string UserId, Browser Browser)> SubscribedAsync()
    {
        var (client, userId) = await app.SignedInUserAsync();
        var browser = new Browser();
        (await PostAsync(client, "/push/subscribe", browser.Fields)).StatusCode.Should().Be(HttpStatusCode.NoContent);
        return (client, userId, browser);
    }

    private async Task<List<PushSubscription>> StoredAsync(string userId)
    {
        await using var db = fixture.CreateContext(userId);
        return await db.PushSubscriptions.AsNoTracking().OrderBy(s => s.Id).ToListAsync();
    }

    [Fact]
    public void A_message_is_encrypted_as_in_the_example_of_RFC_8291()
    {
        using var sender = ECDiffieHellman.Create(new ECParameters
        {
            Curve = ECCurve.NamedCurves.nistP256,
            D = Base64Url.DecodeFromChars("yfWPiYE-n46HLnH0KqZOF1fJJU3MYrct3AELtAQ-oRw"),
        });

        var message = WebPushMessage.Encrypt("When I grow up, I want to be a watermelon"u8.ToArray(),
            "BCVxsr7N_eNgVRqvHtD0zTZsEc6-VV-JvLexhqUzORcxaOzi6-AYWXvTBHm4bjyPjs7Vd8pZGH6SRpkNtoIAiw4", "BTBZMqHH6r4Tts7J_aSIgg",
            sender, Base64Url.DecodeFromChars("DGv6ra1nlYgDCS1FRnbzlw"));

        Base64Url.EncodeToString(message).Should().Be(
            "DGv6ra1nlYgDCS1FRnbzlwAAEABBBP4z9KsN6nGRTbVYI_c7VJSPQTBtkgcy27mlmlMoZIIgDll6e3vCYLocInmYWAmS6TlzAC8wEqKK6PBru3jl7A_yl95bQpu6cVPTpK4Mqgkf1CXztLVBSt2Ks3oZwbuwXPXLWyouBWLVWGNWQexSgSxsj_Qulcy4a-fN");
    }

    [Theory]
    [InlineData("https://web.push.apple.com/abc", true)]
    [InlineData("https://fcm.googleapis.com/fcm/send/abc", true)]
    [InlineData("https://updates.push.services.mozilla.com/wpush/v2/abc", true)]
    [InlineData("https://wns2-am3p.notify.windows.com/w/?token=abc", true)]
    [InlineData("http://web.push.apple.com/abc", false)]
    [InlineData("https://web.push.apple.com:8443/abc", false)]
    [InlineData("https://web.push.apple.com@plate-db/abc", false)]
    [InlineData("https://evilpush.apple.com.example.org/abc", false)]
    [InlineData("https://fcm.googleapis.com.example.org/abc", false)]
    [InlineData("https://172.30.0.10/abc", false)]
    [InlineData("http://plate-db:5432/", false)]
    [InlineData("", false)]
    public async Task Only_the_browsers_push_services_are_called(string endpoint, bool allowed)
    {
        PushSender.IsPushService(endpoint).Should().Be(allowed);
        if (!allowed)
        {
            var (client, userId) = await app.SignedInUserAsync();
            var answer = await PostAsync(client, "/push/subscribe", new(new Browser().Fields) { ["endpoint"] = endpoint });
            answer.StatusCode.Should().Be(HttpStatusCode.BadRequest);
            (await StoredAsync(userId)).Should().BeEmpty();
        }
    }

    [Theory]
    [InlineData("p256dh", "BCVxsr7N")]
    [InlineData("p256dh", "BAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAE")]
    [InlineData("p256dh", "not base64!")]
    [InlineData("auth", "c2hvcnQ")]
    public async Task Keys_that_cannot_encrypt_a_message_are_refused(string field, string value)
    {
        var (client, _) = await app.SignedInUserAsync();
        (await PostAsync(client, "/push/subscribe", new(new Browser().Fields) { [field] = value })).StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task A_test_reaches_the_browser_signed_with_the_key_it_was_subscribed_to()
    {
        var (client, _, browser) = await SubscribedAsync();
        var page = await client.GetStringAsync("/settings/notifications");
        var publicKey = System.Text.RegularExpressions.Regex.Match(page, "data-key=\"([^\"]+)\"").Groups[1].Value;

        (await PostAsync(client, "/push/test", new() { ["endpoint"] = browser.Endpoint })).StatusCode.Should().Be(HttpStatusCode.NoContent);

        var (request, body) = service.Sent.Should().ContainSingle().Subject;
        request.RequestUri.Should().Be(new Uri(browser.Endpoint));
        request.Content!.Headers.ContentEncoding.Should().Equal("aes128gcm");
        request.Headers.GetValues("TTL").Should().Equal("300");
        browser.Read(body).Should().BeEquivalentTo(new Dictionary<string, string>
        {
            ["title"] = "Notifications work", ["body"] = "This is how Plate reaches you.", ["url"] = "/settings/notifications", ["tag"] = "test",
        });

        var authorization = request.Headers.GetValues("Authorization").Single();
        authorization.Should().EndWith($", k={publicKey}");
        var token = authorization["vapid t=".Length..authorization.IndexOf(',')].Split('.');
        var claims = JsonSerializer.Deserialize<JsonElement>(Base64Url.DecodeFromChars(token[1]));
        claims.GetProperty("aud").GetString().Should().Be("https://web.push.apple.com");
        claims.GetProperty("exp").GetInt64().Should().BeInRange(DateTimeOffset.UtcNow.AddHours(1).ToUnixTimeSeconds(), DateTimeOffset.UtcNow.AddHours(24).ToUnixTimeSeconds());
        var point = Base64Url.DecodeFromChars(publicKey);
        using var key = ECDsa.Create(new ECParameters { Curve = ECCurve.NamedCurves.nistP256, Q = new ECPoint { X = point[1..33], Y = point[33..] } });
        key.VerifyData(Encoding.ASCII.GetBytes($"{token[0]}.{token[1]}"), Base64Url.DecodeFromChars(token[2]), HashAlgorithmName.SHA256).Should().BeTrue();
    }

    [Fact]
    public async Task A_browser_belongs_to_the_account_that_used_it_last_and_nobody_else_can_reach_it()
    {
        var (first, firstId, browser) = await SubscribedAsync();
        var (second, secondId) = await app.SignedInUserAsync();

        (await PostAsync(second, "/push/test", new() { ["endpoint"] = browser.Endpoint })).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        await PostAsync(second, "/push/unsubscribe", new() { ["endpoint"] = browser.Endpoint });
        (await StoredAsync(firstId)).Should().ContainSingle("another account can't turn it off");
        service.Sent.Should().BeEmpty();

        (await PostAsync(second, "/push/subscribe", browser.Fields)).EnsureSuccessStatusCode();
        (await StoredAsync(firstId)).Should().BeEmpty();
        (await StoredAsync(secondId)).Should().ContainSingle();
        (await PostAsync(first, "/push/test", new() { ["endpoint"] = browser.Endpoint })).StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task Repeating_a_subscription_writes_nothing_and_the_oldest_of_too_many_goes()
    {
        var (client, userId, browser) = await SubscribedAsync();
        var before = (await StoredAsync(userId)).Single();
        await PostAsync(client, "/push/subscribe", browser.Fields);
        (await StoredAsync(userId)).Single().Should().BeEquivalentTo(before);

        for (var i = 0; i < PushSubscription.MaxPerUser; i++)
        {
            await PostAsync(client, "/push/subscribe", new Browser().Fields);
        }

        (await StoredAsync(userId)).Should().HaveCount(PushSubscription.MaxPerUser).And.NotContain(s => s.Endpoint == browser.Endpoint);
    }

    [Fact]
    public async Task Logging_out_turns_this_browser_off_and_log_out_everywhere_all_of_them()
    {
        var (client, userId, browser) = await SubscribedAsync();
        await PostAsync(client, "/push/subscribe", new Browser().Fields);
        await PostAsync(client, "/account/logout", new() { ["pushEndpoint"] = browser.Endpoint });
        (await StoredAsync(userId)).Should().ContainSingle().Which.Endpoint.Should().NotBe(browser.Endpoint);

        var (other, otherId, _) = await SubscribedAsync();
        await PostAsync(other, "/push/subscribe", new Browser().Fields);
        await PostAsync(other, "/settings/logout-everywhere", []);
        (await StoredAsync(otherId)).Should().BeEmpty();
        (await StoredAsync(userId)).Should().ContainSingle("it is another account's");
    }

    [Theory]
    [InlineData(HttpStatusCode.Gone, 0)]
    [InlineData(HttpStatusCode.NotFound, 0)]
    [InlineData(HttpStatusCode.ServiceUnavailable, 1)]
    public async Task A_browser_that_is_gone_is_forgotten_but_not_one_whose_service_is_down(HttpStatusCode answer, int left)
    {
        var (client, userId, browser) = await SubscribedAsync();
        service.Answer = answer;
        (await PostAsync(client, "/push/test", new() { ["endpoint"] = browser.Endpoint })).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await StoredAsync(userId)).Should().HaveCount(left);
    }

    [Fact]
    public async Task The_key_is_stored_encrypted_and_a_lost_one_is_replaced_with_its_subscriptions()
    {
        // Its own database: the key is shared by every account in one.
        var own = await fixture.CopyDatabaseAsync(seeded: false);
        await using var db = fixture.CreateContext(null, own);
        var user = new AppUser { UserName = "push@test.local", Email = "push@test.local" };
        db.Users.Add(user);
        db.PushSubscriptions.Add(new PushSubscription { UserId = user.Id, Endpoint = "https://web.push.apple.com/a", P256dh = "k", Auth = "a", CreatedAt = DateTimeOffset.UtcNow });
        await db.SaveChangesAsync();
        var services = new ServiceCollection().AddScoped(_ => fixture.CreateContext(null, own)).BuildServiceProvider();
        PushKeys Keys(IDataProtectionProvider protection) => new(services.GetRequiredService<IServiceScopeFactory>(), protection, TimeProvider.System, NullLogger<PushKeys>.Instance);

        var protection = new EphemeralDataProtectionProvider();
        var first = await Keys(protection).PublicKeyAsync(default);
        (await Keys(protection).PublicKeyAsync(default)).Should().Be(first, "a restart keeps it");
        (await db.AppSettings.AsNoTracking().SingleAsync(s => s.Name == PushKeys.SettingName)).Value.Should().NotContain("PRIVATE").And.NotContain(first);
        (await db.PushSubscriptions.IgnoreQueryFilters().CountAsync()).Should().Be(1);

        (await Keys(new EphemeralDataProtectionProvider()).PublicKeyAsync(default)).Should().NotBe(first);
        (await db.PushSubscriptions.IgnoreQueryFilters().CountAsync()).Should().Be(0, "browsers subscribed to the lost key can't be reached");
    }

    private WeighInReminders Reminders(TimeProvider clock) =>
        new(app.Services.GetRequiredService<IServiceScopeFactory>(), clock, app.Services.GetRequiredService<Localizer>(), NullLogger<WeighInReminders>.Instance);

    [Fact]
    public async Task The_reminder_comes_at_its_time_on_the_persons_clock_once_and_in_their_language()
    {
        var (client, userId, browser) = await SubscribedAsync();
        // 07:30 in Tokyo on 30 December is 22:30 UTC on the 29th.
        await using (var db = fixture.CreateContext(userId))
        {
            await db.Profiles.ExecuteUpdateAsync(s => s.SetProperty(p => p.TimeZoneId, "Asia/Tokyo").SetProperty(p => p.Language, Language.Bulgarian));
        }

        (await PostAsync(client, "/settings/notifications", new() { ["weighInReminder"] = "true", ["weighInReminderTime"] = "07:30", ["days"] = "Wednesday", ["restAlerts"] = "false", ["autosave"] = "true" })).EnsureSuccessStatusCode();
        var clock = new Clock(new DateTimeOffset(2026, 12, 29, 22, 29, 0, TimeSpan.Zero));
        var reminders = Reminders(clock);

        (await reminders.SendDueAsync(default)).Should().Be(0);
        clock.Now = clock.Now.AddMinutes(1);
        (await reminders.SendDueAsync(default)).Should().Be(1);
        (await reminders.SendDueAsync(default)).Should().Be(0, "once a day");
        browser.Read(service.Sent.Should().ContainSingle().Subject.Body).Should().Contain("title", "Време е за кантара").And.Contain("url", "/today#weightKg").And.Contain("tag", "weigh-in");

        clock.Now = clock.Now.AddDays(1);
        (await reminders.SendDueAsync(default)).Should().Be(0, "only Wednesday is picked");
        clock.Now = clock.Now.AddDays(6);
        (await reminders.SendDueAsync(default)).Should().Be(1);
    }

    [Fact]
    public async Task No_reminder_for_a_day_that_is_weighed_or_a_person_who_did_not_ask()
    {
        var clock = new Clock(new DateTimeOffset(2026, 12, 29, 5, 30, 0, TimeSpan.Zero)); // 07:30 in Sofia
        var (_, weighed, _) = await SubscribedAsync();
        await SubscribedAsync(); // didn't ask
        await using (var db = fixture.CreateContext(weighed))
        {
            await db.Profiles.ExecuteUpdateAsync(s => s.SetProperty(p => p.WeighInReminder, true));
            db.Bodyweights.Add(new BodyweightEntry { UserId = weighed, Date = new DateOnly(2026, 12, 29), WeightKg = 80 });
            await db.SaveChangesAsync();
        }

        (await Reminders(clock).SendDueAsync(default)).Should().Be(0);
        service.Sent.Should().BeEmpty();
        clock.Now = clock.Now.AddDays(1);
        (await Reminders(clock).SendDueAsync(default)).Should().Be(1);
    }

    [Fact]
    public async Task A_reminder_that_did_not_get_out_is_tried_again()
    {
        var (_, userId, _) = await SubscribedAsync();
        await using var db = fixture.CreateContext(userId);
        await db.Profiles.ExecuteUpdateAsync(s => s.SetProperty(p => p.WeighInReminder, true));
        var clock = new Clock(new DateTimeOffset(2026, 12, 29, 5, 30, 0, TimeSpan.Zero));

        service.Answer = HttpStatusCode.BadGateway;
        (await Reminders(clock).SendDueAsync(default)).Should().Be(0);
        service.Answer = HttpStatusCode.Created;
        clock.Now = clock.Now.AddMinutes(1);
        (await Reminders(clock).SendDueAsync(default)).Should().Be(1);
    }

    [Fact]
    public async Task Settings_say_when_a_reminder_has_no_device_to_come_to()
    {
        var (client, userId, browser) = await SubscribedAsync();
        (await client.GetStringAsync("/settings")).Should().NotContain("Weigh-in at").And.NotContain("Off on every device");
        await using var db = fixture.CreateContext(userId);
        await db.Profiles.ExecuteUpdateAsync(s => s.SetProperty(p => p.WeighInReminder, true));
        (await client.GetStringAsync("/settings")).Should().Contain("Weigh-in at 07:30");

        await db.PushSubscriptions.Where(s => s.Endpoint == browser.Endpoint).ExecuteDeleteAsync();
        await SubscribedAsync(); // someone else's browser
        (await client.GetStringAsync("/settings")).Should().Contain("Off on every device").And.NotContain("Weigh-in at");
    }

    [Fact]
    public async Task A_reminder_needs_a_day()
    {
        var (client, userId) = await app.SignedInUserAsync();
        (await PostAsync(client, "/settings/notifications", new() { ["weighInReminder"] = "true", ["autosave"] = "true" })).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await PostAsync(client, "/settings/notifications", new() { ["weighInReminder"] = "true", ["days"] = "128", ["autosave"] = "true" })).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        await using var db = fixture.CreateContext(userId);
        (await db.Profiles.SingleAsync()).Should().Match<UserProfile>(p => !p.WeighInReminder && p.WeighInReminderDays == WeekDays.All && p.RestAlerts);
    }

    private async Task<int> ActiveSessionAsync(string userId)
    {
        await using var db = fixture.CreateContext(userId);
        var session = new WorkoutSession { UserId = userId, StartedAt = DateTimeOffset.UtcNow };
        db.Sessions.Add(session);
        await db.SaveChangesAsync();
        return session.Id;
    }

    private RestAlerts Rests => app.Services.GetRequiredService<RestAlerts>();

    private async Task EndedAsync()
    {
        for (var i = 0; i < 100 && Rests.Count > 0; i++)
        {
            await Task.Delay(100);
        }

        Rests.Count.Should().Be(0);
    }

    [Fact]
    public async Task A_rest_alert_comes_when_the_rest_ends_on_the_phone_it_was_started_on()
    {
        var (client, userId, browser) = await SubscribedAsync();
        await PostAsync(client, "/push/subscribe", new Browser().Fields); // a second device, which stays quiet
        var session = await ActiveSessionAsync(userId);
        Task<HttpResponseMessage> RestAsync(int seconds, string next = "") => PostAsync(client, "/push/rest", new() { ["endpoint"] = browser.Endpoint, ["sessionId"] = $"{session}", ["seconds"] = $"{seconds}", ["next"] = next });

        (await RestAsync(600)).StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await RestAsync(1, "Next: Squat · 80 kg × 8")).EnsureSuccessStatusCode(); // the next set's rest takes its place
        Rests.Count.Should().Be(1);
        await EndedAsync();

        var (request, body) = service.Sent.Should().ContainSingle().Subject;
        request.RequestUri!.AbsoluteUri.Should().Be(browser.Endpoint);
        browser.Read(body).Should().Contain("title", "Rest over").And.Contain("body", "Next: Squat · 80 kg × 8").And.Contain("url", $"/train/sessions/{session}").And.Contain("tag", "rest");

        await RestAsync(600);
        await RestAsync(0);
        await EndedAsync();
        service.Sent.Should().ContainSingle("the rest was skipped");

        await RestAsync(1);
        await EndedAsync();
        browser.Read(service.Sent.ElementAt(1).Body).Should().Contain("title", "Rest over").And.Contain("body", "", "no set is left");
        await RestAsync(1, new string('x', 5000));
        await EndedAsync();
        browser.Read(service.Sent.ElementAt(2).Body)["body"].Should().HaveLength(RestAlerts.MaxNextLength);
    }

    [Fact]
    public async Task No_rest_alert_for_a_finished_or_someone_elses_workout_or_when_it_is_turned_off()
    {
        var (client, userId, browser) = await SubscribedAsync();
        var (_, otherId) = await app.SignedInUserAsync();
        var others = await ActiveSessionAsync(otherId);
        var own = await ActiveSessionAsync(userId);
        Task<HttpResponseMessage> RestAsync(int session) => PostAsync(client, "/push/rest", new() { ["endpoint"] = browser.Endpoint, ["sessionId"] = $"{session}", ["seconds"] = "1" });

        await RestAsync(others);
        await EndedAsync();
        await using var db = fixture.CreateContext(userId);
        await db.Sessions.ExecuteUpdateAsync(s => s.SetProperty(x => x.EndedAt, DateTimeOffset.UtcNow));
        await RestAsync(own);
        await EndedAsync();
        await db.Sessions.ExecuteUpdateAsync(s => s.SetProperty(x => x.EndedAt, (DateTimeOffset?)null));
        await db.Profiles.ExecuteUpdateAsync(s => s.SetProperty(p => p.RestAlerts, false));
        await RestAsync(own);
        Rests.Count.Should().Be(0);
        service.Sent.Should().BeEmpty();
    }
}
