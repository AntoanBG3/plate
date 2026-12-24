using System.Net;
using System.Text.RegularExpressions;
using FluentAssertions;
using Plate.Web.Cli;
using Plate.Web.Features.Admin;
using Microsoft.EntityFrameworkCore;

namespace Plate.Web.Tests;

/// <summary>The pages for trainers' programs (SPEC 14.1): who gets in, and the way from a new program to an accepted one.</summary>
public class ProgramPageTests(PostgresFixture fixture) : IDisposable, IClassFixture<PostgresFixture>
{
    private readonly AppFactory app = new(fixture);

    public void Dispose() => app.Dispose();

    private static async Task<(HttpClient Client, string Email)> TrainerAsync(AppFactory app)
    {
        var (email, password) = await app.CreateUserAsync();
        (await RoleCommand.RunAsync(app.Services, ["role", "grant", "trainer", "--email", email], new StringWriter())).Should().Be(0);
        var client = app.NewClient();
        await AppFactory.LoginAsync(client, email, password);
        return (client, email);
    }

    private static async Task<string> PageAsync(HttpClient client, string path) => WebUtility.HtmlDecode(await client.GetStringAsync(path));

    /// <summary>Posts a form as the pages do and returns where it leads.</summary>
    private static async Task<string> PostAsync(HttpClient client, string path, Dictionary<string, string>? fields = null)
    {
        var response = await AppFactory.PostAsync(client, path, await AppFactory.TokenAsync(client, "/train"), fields);
        response.StatusCode.Should().Be(HttpStatusCode.Redirect, $"{path}: {await response.Content.ReadAsStringAsync()}");
        return response.Headers.Location!.OriginalString;
    }

    /// <summary>A program with one workout with a bench press, made through the pages.</summary>
    private async Task<(string Program, string Workout)> CreateProgramAsync(HttpClient trainer)
    {
        var program = await PostAsync(trainer, "/train/programs", new() { ["name"] = "Strength" });
        program.Should().MatchRegex(@"^/train/programs/\d+$");
        var workout = await PostAsync(trainer, $"{program}/workouts", new() { ["name"] = "Day 1" });
        workout.Should().MatchRegex(@"^/train/templates/\d+$", "a new workout opens in the template editor");
        await using var db = fixture.CreateContext(null);
        var bench = await db.Exercises.Where(e => e.Name == "Bench press").Select(e => e.Id).SingleAsync();
        await PostAsync(trainer, $"{workout}/exercises", new() { ["exerciseIds"] = bench.ToString() });
        return (program, workout);
    }

    [Fact]
    public async Task Only_a_trainer_can_open_the_trainers_pages()
    {
        var (trainer, _) = await TrainerAsync(app);
        var (program, _) = await CreateProgramAsync(trainer);
        (await PageAsync(trainer, "/train")).Should().Contain("href=\"/train/programs\"");
        (await PageAsync(trainer, "/train/programs")).Should().Contain($"href=\"{program}\"").And.Contain("1 workout · 0 people");

        var (other, _) = await app.SignedInClientAsync();
        (await PageAsync(other, "/train")).Should().NotContain("/train/programs");
        var token = await AppFactory.TokenAsync(other, "/train");
        foreach (var path in new[] { "/train/programs", program })
        {
            (await other.GetAsync(path)).StatusCode.Should().Be(HttpStatusCode.NotFound, path);
            (await app.NewClient().GetAsync(path)).Headers.Location!.AbsolutePath.Should().Be("/account/login", path);
        }

        foreach (var path in new[] { "/train/programs", program, $"{program}/delete", $"{program}/workouts", $"{program}/people", $"{program}/people/1/remove" })
        {
            (await AppFactory.PostAsync(other, path, token, new() { ["name"] = "Mine" })).StatusCode.Should().Be(HttpStatusCode.NotFound, path);
        }
    }

    [Fact]
    public async Task Without_the_role_the_pages_close_at_the_next_sign_in()
    {
        var (email, password) = await app.CreateUserAsync();
        async Task<HttpStatusCode> StatusAsync()
        {
            var client = app.NewClient();
            await AppFactory.LoginAsync(client, email, password);
            return (await client.GetAsync("/train/programs")).StatusCode;
        }

        await RoleCommand.RunAsync(app.Services, ["role", "grant", "trainer", "--email", email], new StringWriter());
        (await StatusAsync()).Should().Be(HttpStatusCode.OK);
        await RoleCommand.RunAsync(app.Services, ["role", "revoke", "trainer", "--email", email], new StringWriter());
        (await StatusAsync()).Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task A_program_goes_from_the_trainer_to_the_persons_templates()
    {
        var (trainer, _) = await TrainerAsync(app);
        var (program, workout) = await CreateProgramAsync(trainer);
        var editor = await PageAsync(trainer, workout);
        editor.Should().Contain($"href=\"{program}\"", "a workout of a program goes back to the program").And.Contain("Remove this workout from the program?")
            .And.NotContain("Archive template").And.NotContain("Exercise settings");

        var (person, email) = await app.SignedInClientAsync();
        (await PostAsync(trainer, $"{program}/people", new() { ["email"] = email })).Should().Be(program);
        (await PageAsync(trainer, program)).Should().Contain($"Assigned to {email}. They will see it on Today.").And.Contain("Waiting for an answer");

        var link = Regex.Match(await PageAsync(person, "/today"), "href=\"(/train/assigned/\\d+)\"[^>]*data-new-program").Groups[1].Value;
        link.Should().NotBeEmpty("Today shows a program that waits for an answer");
        (await PageAsync(person, "/train")).Should().Contain("Programs from a trainer").And.Contain($"href=\"{link}\"");
        (await PageAsync(person, link)).Should().Contain("Program from Test").And.Contain("Day 1").And.Contain("Bench press").And.Contain("8–12 reps · 3 sets · rest 2:00");

        (await PostAsync(person, $"{link}/accept")).Should().Be("/train");

        (await PageAsync(person, "/train")).Should().Contain("Program accepted.").And.Contain("Day 1");
        (await PageAsync(person, "/today")).Should().NotContain("data-new-program");
        (await PageAsync(person, link)).Should().Contain("0 workouts done").And.Contain("Leave the program").And.NotContain($"action=\"{link}/accept\"");
        (await PageAsync(trainer, program)).Should().Contain("Accepted · 0 workouts done");
        (await PageAsync(person, "/train/templates")).Should().Contain("Day 1").And.Contain("Archive template").And.NotContain(workout);

        (await PostAsync(person, $"{link}/decline")).Should().Be("/train");
        (await PageAsync(person, "/train")).Should().NotContain("Programs from a trainer").And.Contain("Day 1", "leaving keeps the workouts");
        (await PageAsync(trainer, program)).Should().Contain("Declined").And.NotContain("workouts done</div>");
    }

    [Fact]
    public async Task Changing_a_programs_workouts_returns_to_the_program()
    {
        var (trainer, _) = await TrainerAsync(app);
        var (program, workout) = await CreateProgramAsync(trainer);
        var second = await PostAsync(trainer, $"{program}/workouts", new() { ["name"] = "Day 2" });

        (await PostAsync(trainer, $"{second}/move", new() { ["direction"] = "-1" })).Should().Be(program);
        (await PostAsync(trainer, $"{workout}/archive")).Should().Be(program);
        (await PageAsync(trainer, program)).Should().Contain("Day 2").And.NotContain("Day 1");

        (await PostAsync(trainer, $"{program}/delete")).Should().Be("/train/programs");
        (await PageAsync(trainer, "/train/programs")).Should().Contain("Program deleted.").And.Contain("No programs yet");
        (await trainer.GetAsync(program)).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await trainer.GetAsync(second)).StatusCode.Should().Be(HttpStatusCode.NotFound, "its workouts are gone with it");
    }

    [Fact]
    public async Task The_name_and_description_save_themselves()
    {
        var (trainer, _) = await TrainerAsync(app);
        var (program, _) = await CreateProgramAsync(trainer);
        var token = await AppFactory.TokenAsync(trainer, program);

        var saved = await AppFactory.PostAsync(trainer, program, token, new() { ["name"] = "Сила", ["description"] = "Три пъти седмично" });

        saved.StatusCode.Should().Be(HttpStatusCode.NoContent);
        saved.Headers.GetValues("HX-Trigger").Single().Should().Contain("gym:renamed").And.MatchRegex(@"^[\x20-\x7e]+$", "headers are ASCII");
        (await PageAsync(trainer, program)).Should().Contain("<h1 class=\"large-title\">Сила</h1>").And.Contain(">Три пъти седмично</textarea>");
        (await AppFactory.PostAsync(trainer, program, token, new() { ["name"] = " " })).StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task Assigning_is_limited_so_it_cant_be_used_to_look_for_accounts()
    {
        using var limited = new AppFactory(fixture, settings: new Dictionary<string, string?> { ["RateLimits:AssignPerWindow"] = "2" });
        var (trainer, _) = await TrainerAsync(limited);
        var (program, _) = await CreateProgramAsync(trainer);
        var token = await AppFactory.TokenAsync(trainer, program);
        Task<HttpResponseMessage> TryAsync() => AppFactory.PostAsync(trainer, $"{program}/people", token, new() { ["email"] = $"{Guid.NewGuid():N}@test.local" });

        for (var i = 0; i < 2; i++)
        {
            var response = await TryAsync();
            response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
            WebUtility.HtmlDecode(await response.Content.ReadAsStringAsync()).Should().Contain("There is no account with the email");
        }

        (await TryAsync()).StatusCode.Should().Be(HttpStatusCode.TooManyRequests);
    }

    [Fact]
    public async Task A_new_comment_is_on_Today_until_it_is_read()
    {
        var (trainer, _) = await TrainerAsync(app);
        var (program, _) = await CreateProgramAsync(trainer);
        var (person, email) = await app.SignedInClientAsync();
        await PostAsync(trainer, $"{program}/people", new() { ["email"] = email });
        var link = Regex.Match(await PageAsync(person, "/today"), "href=\"(/train/assigned/\\d+)\"").Groups[1].Value;
        await PostAsync(person, $"{link}/accept");

        (await PostAsync(trainer, $"{program}/comments", new() { ["text"] = "Lower the bar <slowly>" })).Should().Be(program);
        (await PageAsync(trainer, program)).Should().Contain("Comment added.").And.Contain("Lower the bar <slowly>").And.Contain("For everyone");

        (await PageAsync(person, "/today")).Should().Contain("New comment from Test").And.Contain(link);
        (await PageAsync(person, "/train")).Should().Contain("aria-label=\"1 new comment\"");
        (await person.GetStringAsync(link)).Should().Contain("Comments from Test").And.Contain("Lower the bar &lt;slowly&gt;");
        var seen = Regex.Match(await PageAsync(person, link), "hx-post=\"(.+/seen)\" hx-vals='{\"commentId\": (\\d+)}'");
        var response = await AppFactory.PostAsync(person, seen.Groups[1].Value, await AppFactory.TokenAsync(person, "/train"), new() { ["commentId"] = seen.Groups[2].Value });
        response.StatusCode.Should().Be(HttpStatusCode.NoContent);

        (await PageAsync(person, "/today")).Should().NotContain("New comment from");
        (await PageAsync(person, link)).Should().Contain("Lower the bar").And.NotContain("/seen");
    }
}
