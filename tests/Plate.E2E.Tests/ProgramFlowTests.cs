using FluentAssertions;
using Plate.Web.Cli;
using Microsoft.Playwright;

namespace Plate.E2E.Tests;

/// <summary>A trainer's program from its first name to a workout done from it (SPEC 14.1), on two phones in Bulgarian.</summary>
public class ProgramFlowTests(E2EFixture app) : IClassFixture<E2EFixture>
{
    /// <summary>A Bulgarian account with the trainer role, signed in after getting it.</summary>
    private async Task<Phone> TrainerPhoneAsync(int width)
    {
        var (email, password) = await app.App.CreateUserAsync();
        (await RoleCommand.RunAsync(app.App.Services, ["role", "grant", "trainer", "--email", email], new StringWriter())).Should().Be(0);
        var phone = await app.PhoneAsync(E2EFixture.Chromium, width);
        phone.Email = email;
        await phone.SignInAsync(email, password);
        await phone.WithTargetsAsync(app, bulgarian: true);
        return phone;
    }

    [Fact]
    public async Task A_trainer_assigns_a_program_and_sees_when_its_workout_is_done()
    {
        await using var trainer = await TrainerPhoneAsync(390);
        await trainer.GoAsync("/train");
        await trainer.NavigateByAsync(() => trainer.Page.Locator(".row-link", new() { HasTextString = "Програми за други" }).TapAsync(), "/train/programs");
        await trainer.Page.FillAsync("#name", "Сила за начинаещи");
        await trainer.NavigateByAsync(() => trainer.TapAsync("form[action='/train/programs'] button[type=submit]"));
        var program = new Uri(trainer.Page.Url).AbsolutePath;
        program.Should().MatchRegex(@"^/train/programs/\d+$");

        // The description saves itself; a workout opens in the template editor and leads back to the program.
        await trainer.Page.FillAsync("#description", "Два пъти седмично");
        await trainer.Page.Locator("#description").BlurAsync();
        await trainer.Page.Locator(".autosave-status [data-state=saved]").WaitForAsync();
        await trainer.Page.FillAsync("#workout-name", "Ден А");
        await trainer.NavigateByAsync(() => trainer.TapAsync($"form[action='{program}/workouts'] button[type=submit]"));
        await trainer.NavigateByAsync(() => trainer.TapAsync("a[href$='/add-exercise']"));
        await trainer.Page.Locator("[data-filter-item]").Filter(new() { HasText = "Лежанка" }).First.TapAsync();
        await trainer.NavigateByAsync(() => trainer.TapAsync("[data-pick-submit]"));
        await trainer.NavigateByAsync(() => trainer.TapAsync(".topbar-back"), program);
        (await trainer.Page.Locator(".row", new() { HasTextString = "Ден А" }).TextContentAsync()).Should().Contain("1 упражнение");
        (await trainer.Page.InputValueAsync("#description")).Should().Be("Два пъти седмично");

        await using var person = await app.SignedInPhoneAsync(E2EFixture.Chromium);
        await person.WithTargetsAsync(app, bulgarian: true);
        await trainer.Page.FillAsync("#email", person.Email);
        await trainer.NavigateByAsync(() => trainer.TapAsync($"form[action='{program}/people'] button[type=submit]"), program);
        var assigned = trainer.Page.Locator(".row", new() { HasTextString = person.Email });
        (await assigned.TextContentAsync()).Should().Contain("Чака отговор");

        // The person finds it on Today, reads what is in it and what the trainer will see, and accepts.
        await person.GoAsync("/today");
        (await person.Page.Locator("[data-new-program]").TextContentAsync()).Should().Contain("Нова програма от Test").And.Contain("Сила за начинаещи");
        await person.NavigateByAsync(() => person.TapAsync("[data-new-program]"));
        (await person.Page.Locator("#main").TextContentAsync()).Should().Contain("Два пъти седмично").And.Contain("Ден А").And.Contain("Лежанка").And.Contain("Test ще вижда само");
        await person.NavigateByAsync(() => person.Page.GetByRole(AriaRole.Button, new() { Name = "Приеми", Exact = true }).TapAsync(), "/train");

        // Then does the workout as any other of theirs.
        await person.NavigateByAsync(() => person.Page.Locator(".row", new() { HasTextString = "Ден А" }).Locator("button[type=submit]").TapAsync());
        await person.LogSetAsync(person.Page.Locator(".rows.working .set-row").First, "40", "10");
        await person.Page.Locator(".set-row.done").WaitForAsync();
        await person.Page.Locator(".topbar-trailing button[type=submit]").TapAsync();
        await person.NavigateByAsync(() => person.TapAsync("#confirm-sheet [data-confirm-yes]"));
        person.Page.Url.Should().EndWith("/summary");

        await trainer.GoAsync(program);
        (await assigned.TextContentAsync()).Should().Contain("Приета · 1 направена тренировка");
        trainer.ShouldHaveNoErrors();
        person.ShouldHaveNoErrors();
    }

    [Fact]
    public async Task The_program_pages_fit_a_small_phone_and_an_unknown_email_is_said_on_the_spot()
    {
        await using var trainer = await TrainerPhoneAsync(320);
        await using var person = await app.SignedInPhoneAsync(E2EFixture.Chromium, width: 320);
        await person.WithTargetsAsync(app, bulgarian: true);
        await trainer.GoAsync("/train");
        var program = new Uri(await trainer.PostAsync("/train/programs", new() { ["name"] = "Горна и долна част за напреднали, четири дни седмично" })).AbsolutePath;
        var workout = new Uri(await trainer.PostAsync($"{program}/workouts", new() { ["name"] = "Горна част с тежки преси и допълнителна работа за ръце" })).AbsolutePath;
        await trainer.PostAsync($"{workout}/exercises", new() { ["exerciseId"] = (await app.ExerciseIdAsync("Incline dumbbell press")).ToString() });
        await trainer.PostAsync($"{program}/people", new() { ["email"] = person.Email });

        await trainer.FitsAsync("/train/programs");
        await trainer.FitsAsync(workout);
        await trainer.FitsAsync(program);
        // The email stays in the field, so a typing mistake is easy to correct.
        await trainer.Page.FillAsync("#email", "nikoi@test.local");
        await trainer.TapAsync($"form[action='{program}/people'] button[type=submit]");
        await trainer.Page.Locator("#toast", new() { HasTextString = "Няма профил с имейл nikoi@test.local." }).WaitForAsync();
        (await trainer.Page.InputValueAsync("#email")).Should().Be("nikoi@test.local");

        await person.FitsAsync("/today", "[data-new-program]");
        var link = (await person.Page.Locator("[data-new-program]").GetAttributeAsync("href"))!;
        await person.FitsAsync("/train", "main .row-link");
        await person.FitsAsync(link);
        await person.PostAsync($"{link}/accept");
        await person.FitsAsync(link);
        // The refused request above is the one error the console may hold.
        trainer.Errors.Should().OnlyContain(e => e.Contains("400"));
        person.ShouldHaveNoErrors();
    }

    [Theory]
    [InlineData(E2EFixture.Chromium, 390)]
    [InlineData(E2EFixture.WebKit, 320)]
    public async Task A_comment_is_new_on_Today_until_its_page_was_shown(string browser, int width)
    {
        await using var trainer = await TrainerPhoneAsync(390);
        await using var person = await app.SignedInPhoneAsync(browser, width);
        await person.WithTargetsAsync(app, bulgarian: true);
        await trainer.GoAsync("/train");
        var program = new Uri(await trainer.PostAsync("/train/programs", new() { ["name"] = "Сила" })).AbsolutePath;
        var workout = new Uri(await trainer.PostAsync($"{program}/workouts", new() { ["name"] = "Ден А" })).AbsolutePath;
        await trainer.PostAsync($"{workout}/exercises", new() { ["exerciseId"] = (await app.ExerciseIdAsync("Bench press")).ToString() });
        await trainer.PostAsync($"{program}/people", new() { ["email"] = person.Email });
        await person.GoAsync("/today");
        var link = (await person.Page.Locator("[data-new-program]").GetAttributeAsync("href"))!;
        await person.PostAsync($"{link}/accept");

        await trainer.GoAsync(program);
        await trainer.Page.FillAsync("#comment", "Спускай лоста бавно");
        await trainer.Page.SelectOptionAsync("#comment-for", new SelectOptionValue { Label = person.Email });
        await trainer.NavigateByAsync(() => trainer.TapAsync($"form[action='{program}/comments'] button[type=submit]"), program);
        (await trainer.Page.Locator("[data-comments] .row").First.TextContentAsync()).Should().Contain("Спускай лоста бавно").And.Contain($"Само за {person.Email}");

        await person.FitsAsync("/today", "[data-new-program]");
        (await person.Page.Locator("[data-new-program]").TextContentAsync()).Should().Contain("Нов коментар от Test");
        await person.Page.RunAndWaitForResponseAsync(() => person.TapAsync("[data-new-program]"), r => r.Url.EndsWith("/seen", StringComparison.Ordinal));
        (await person.Page.Locator("[data-comments]").TextContentAsync()).Should().Contain("Спускай лоста бавно").And.Contain("Само за теб");
        await person.FitsAsync(link);
        await person.GoAsync("/today");
        (await person.Page.Locator("[data-new-program]").CountAsync()).Should().Be(0);
        trainer.ShouldHaveNoErrors();
        person.ShouldHaveNoErrors();
    }

    [Theory]
    [InlineData(E2EFixture.WebKit, 320)]
    [InlineData(E2EFixture.Chromium, 390)]
    public async Task Asking_to_be_a_trainer_from_settings(string browser, int width)
    {
        await using var phone = await app.SignedInPhoneAsync(browser, width);
        await phone.WithTargetsAsync(app, bulgarian: true);
        await phone.GoAsync("/settings");
        await phone.NavigateByAsync(() => phone.TapAsync("main a[href='/settings/trainer']"), "/settings/trainer");
        await phone.FitsAsync("/settings/trainer");
        await phone.Page.FillAsync("#message", "Тренирам начинаещи");
        await phone.NavigateByAsync(() => phone.TapAsync("form[action='/settings/trainer'] button[type=submit]"), "/settings/trainer");
        (await phone.Page.Locator("[data-trainer-request]").TextContentAsync()).Should().Contain("Чака администратора").And.Contain("Тренирам начинаещи");
        await phone.FitsAsync("/settings/trainer");
        phone.ShouldHaveNoErrors();
    }
}
