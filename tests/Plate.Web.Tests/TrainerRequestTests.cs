using System.Net;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Plate.Core.Domain;
using Plate.Web.Cli;
using Plate.Web.Data;
using Plate.Web.Features;
using Plate.Web.Features.Admin;
using Plate.Web.Features.Programs;
using Plate.Web.Features.Users;

namespace Plate.Web.Tests;

/// <summary>Asking to be a trainer and the administrator's answer (SPEC 14.13).</summary>
public class TrainerRequestTests(PostgresFixture fixture) : IDisposable, IClassFixture<PostgresFixture>
{
    private readonly AppFactory app = new(fixture);

    public void Dispose() => app.Dispose();

    private static async Task<string> PageAsync(HttpClient client, string path) => WebUtility.HtmlDecode(await client.GetStringAsync(path));

    private static async Task PostAsync(HttpClient client, string page, string path, Dictionary<string, string>? fields = null)
    {
        var response = await AppFactory.PostAsync(client, path, await AppFactory.TokenAsync(client, page), fields);
        response.StatusCode.Should().Be(HttpStatusCode.Redirect, $"{path}: {await response.Content.ReadAsStringAsync()}");
    }

    private async Task<TrainerRequest?> RequestOfAsync(string userId)
    {
        await using var db = fixture.CreateContext(userId);
        return await db.TrainerRequests.SingleOrDefaultAsync();
    }

    [Fact]
    public async Task An_approved_request_makes_the_account_a_trainer()
    {
        var (email, password) = await app.CreateUserAsync();
        var person = app.NewClient();
        await AppFactory.LoginAsync(person, email, password);
        (await PageAsync(person, "/settings")).Should().Contain("Become a trainer");
        await PostAsync(person, "/settings/trainer", "/settings/trainer", new() { ["message"] = " I train <beginners> " });
        (await PageAsync(person, "/settings/trainer")).Should().Contain("Waiting for the administrator").And.Contain("Withdraw the request");
        (await PageAsync(person, "/settings")).Should().Contain("Waiting for the administrator");

        var admin = await AdminTests.UnlockedDevAsync(app);
        (await PageAsync(admin, "/admin")).Should().Contain("data-waiting-trainers");
        (await admin.GetStringAsync("/admin/users")).Should().Contain("I train &lt;beginners&gt;").And.Contain("They want to be trainers");
        string id;
        await using (var db = fixture.CreateContext(null))
        {
            id = await db.Users.Where(u => u.Email == email).Select(u => u.Id).SingleAsync();
        }

        await PostAsync(admin, "/admin/users", $"/admin/users/{id}/trainer-request", new() { ["approved"] = "true" });

        (await PageAsync(admin, "/admin/users")).Should().Contain($"{email} is a trainer now.").And.NotContain($"/admin/users/{id}/trainer-request");
        (await RequestOfAsync(id))!.Should().Match<TrainerRequest>(r => r.Status == TrainerRequestStatus.Approved && r.DecidedAt != null);
        (await PageAsync(person, "/settings/trainer")).Should().Contain("You are a trainer", "it is read from the database, before the cookie learns of it");
        await AppFactory.LoginAsync(person = app.NewClient(), email, password);
        (await person.GetAsync("/train/programs")).StatusCode.Should().Be(HttpStatusCode.OK);
        (await PageAsync(person, "/settings")).Should().NotContain("Become a trainer");

        // Answered once: the other button on a page opened earlier finds nothing.
        var late = await AppFactory.PostAsync(admin, $"/admin/users/{id}/trainer-request", await AppFactory.TokenAsync(admin, "/admin/users"), new() { ["approved"] = "false" });
        late.StatusCode.Should().Be(HttpStatusCode.NotFound);
        await using (var db = fixture.CreateContext(null))
        {
            (await db.AdminAudit.Where(a => a.Target == email).Select(a => a.Action).ToListAsync()).Should().Equal(AuditActions.RoleGrant);
        }
    }

    [Fact]
    public async Task A_declined_request_gives_nothing_and_can_be_sent_again()
    {
        var (person, id) = await app.SignedInUserAsync();
        await PostAsync(person, "/settings/trainer", "/settings/trainer");
        var admin = await AdminTests.UnlockedDevAsync(app);
        await PostAsync(admin, "/admin/users", $"/admin/users/{id}/trainer-request", new() { ["approved"] = "false" });

        (await PageAsync(person, "/settings/trainer")).Should().Contain("Your request was declined on").And.Contain("Send the request");
        (await person.GetAsync("/train/programs")).StatusCode.Should().Be(HttpStatusCode.NotFound);
        await using (var db = fixture.CreateContext(null))
        {
            var email = await db.Users.Where(u => u.Id == id).Select(u => u.Email).SingleAsync();
            (await db.AdminAudit.SingleAsync(a => a.Target == email)).Action.Should().Be(AuditActions.TrainerDecline);
        }

        await PostAsync(person, "/settings/trainer", "/settings/trainer", new() { ["message"] = "Please" });
        (await RequestOfAsync(id))!.Should().Match<TrainerRequest>(r => r.Status == TrainerRequestStatus.Pending && r.Message == "Please" && r.DecidedAt == null);
        await PostAsync(person, "/settings/trainer", "/settings/trainer/withdraw");
        (await RequestOfAsync(id)).Should().BeNull();
    }

    [Fact]
    public async Task Asking_twice_keeps_the_first_request_and_a_trainer_cant_ask()
    {
        var (_, id) = await app.SignedInUserAsync();
        await using var scope = app.Services.CreateAsyncScope();
        var requests = scope.ServiceProvider.GetRequiredService<TrainerRequests>();
        await requests.AskAsync(id, "First", default);
        await requests.AskAsync(id, "Second", default);
        (await RequestOfAsync(id))!.Message.Should().Be("First");
        await requests.Invoking(r => r.AskAsync(id, new string('x', TrainerRequest.MaxMessageLength + 1), default)).Should().ThrowAsync<ValidationException>();

        // The role given over SSH answers the request too.
        string email;
        await using (var db = fixture.CreateContext(null))
        {
            email = (await db.Users.Where(u => u.Id == id).Select(u => u.Email).SingleAsync())!;
        }

        (await RoleCommand.RunAsync(app.Services, ["role", "grant", "trainer", "--email", email], new StringWriter())).Should().Be(0);
        (await RequestOfAsync(id))!.Status.Should().Be(TrainerRequestStatus.Approved);
        await using var after = app.Services.CreateAsyncScope();
        await after.ServiceProvider.GetRequiredService<TrainerRequests>().Invoking(r => r.AskAsync(id, null, default)).Should().ThrowAsync<ValidationException>();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Someone_joining_can_ask_at_once(bool wantsToTrain)
    {
        string token;
        await using (var db = fixture.CreateContext(null))
        {
            (token, var hash) = InviteRules.NewToken();
            db.Invites.Add(new Invite { TokenHash = hash, CreatedAt = DateTimeOffset.UtcNow, ExpiresAt = DateTimeOffset.UtcNow.AddDays(7) });
            await db.SaveChangesAsync();
        }

        var client = app.NewClient();
        var email = $"{Guid.NewGuid():N}@test.local";
        var fields = new Dictionary<string, string> { ["name"] = "Ivan", ["email"] = email, ["password"] = "correct horse battery" };
        if (wantsToTrain)
        {
            fields["trainer"] = "true";
        }

        await PostAsync(client, $"/join/{token}", $"/join/{token}", fields);

        await using var after = fixture.CreateContext(null);
        var id = await after.Users.Where(u => u.Email == email).Select(u => u.Id).SingleAsync();
        ((await RequestOfAsync(id))?.Status).Should().Be(wantsToTrain ? TrainerRequestStatus.Pending : null);
        (await after.UserRoles.AnyAsync(r => r.UserId == id)).Should().BeFalse("joining doesn't give the role");
    }
}
