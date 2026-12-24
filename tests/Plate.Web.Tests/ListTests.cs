using System.Net;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Plate.Core.Domain;
using Plate.Web.Data;
using Plate.Web.Features;
using Plate.Web.Features.Admin;
using Plate.Web.Features.Food;
using Plate.Web.Features.Training;
using Plate.Web.ViewModels;

namespace Plate.Web.Tests;

/// <summary>The long lists: searched, filtered, sorted and read a page at a time (SPEC 14.15).</summary>
public class ListTests(PostgresFixture fixture) : IDisposable, IClassFixture<PostgresFixture>
{
    private static readonly DateTimeOffset Start = new(2026, 1, 1, 8, 0, 0, TimeSpan.Zero);

    private readonly AppFactory app = new(fixture);

    public void Dispose() => app.Dispose();

    private static string Tag() => Guid.NewGuid().ToString("N")[..8];

    /// <summary>One workout a day from 1 January, each a minute longer than the one before, and one in progress after them.</summary>
    private static async Task AddWorkoutsAsync(UserScope s, int finished)
    {
        for (var i = 0; i < finished; i++)
        {
            s.Db.Sessions.Add(new WorkoutSession { UserId = s.UserId, StartedAt = Start.AddDays(i), EndedAt = Start.AddDays(i).AddMinutes(20 + i) });
        }

        s.Db.Sessions.Add(new WorkoutSession { UserId = s.UserId, StartedAt = Start.AddDays(finished) });
        await s.Db.SaveChangesAsync();
    }

    [Fact]
    public async Task The_history_reaches_every_workout_a_page_at_a_time()
    {
        await using var s = new UserScope(fixture, await fixture.CreateUserAsync());
        await using var other = new UserScope(fixture, await fixture.CreateUserAsync());
        await AddWorkoutsAsync(s, SessionService.HistoryPageSize + 4);
        await AddWorkoutsAsync(other, 2);

        var first = await s.Sessions.HistoryAsync(HistorySort.Newest, 1, default);
        var second = await s.Sessions.HistoryAsync(HistorySort.Newest, 2, default);
        (first.Total, first.Pages, first.Items.Count, second.Items.Count).Should().Be((35, 2, 30, 5), "34 finished and one in progress");
        first.Items.Concat(second.Items).Select(w => w.StartedAt).Should().OnlyHaveUniqueItems().And.BeInDescendingOrder();

        (await s.Sessions.HistoryAsync(HistorySort.Oldest, 1, default)).Items[0].StartedAt.Should().Be(Start);
        var longest = await s.Sessions.HistoryAsync(HistorySort.Longest, 1, default);
        longest.Items[0].StartedAt.Should().Be(Start.AddDays(33), "the last finished one took 53 minutes");
        (await s.Sessions.HistoryAsync(HistorySort.Longest, 2, default)).Items[^1].EndedAt.Should().BeNull("a workout in progress has no length yet");
    }

    [Theory]
    [InlineData(0, 1)]
    [InlineData(-3, 1)]
    [InlineData(99, 2)]
    public async Task A_page_that_does_not_exist_is_the_closest_one(int asked, int shown)
    {
        await using var s = new UserScope(fixture, await fixture.CreateUserAsync());
        await AddWorkoutsAsync(s, SessionService.HistoryPageSize);
        (await s.Sessions.HistoryAsync(HistorySort.Newest, asked, default)).Number.Should().Be(shown);
    }

    [Fact]
    public async Task The_history_page_keeps_the_order_in_its_links_and_has_months_only_by_date()
    {
        var (client, userId) = await app.SignedInUserAsync();
        await using var s = new UserScope(fixture, userId);
        async Task<string> PageAsync(string path) => WebUtility.HtmlDecode(await client.GetStringAsync(path));
        (await PageAsync("/train/history")).Should().Contain("No workouts yet").And.NotContain("name=\"sort\"");
        await AddWorkoutsAsync(s, SessionService.HistoryPageSize + 5);

        (await PageAsync("/train/history")).Should().Contain("Page 1 of 2").And.Contain("href=\"/train/history?page=2\"").And.Contain("February 2026");
        (await PageAsync("/train/history?sort=Oldest&page=2")).Should().Contain("href=\"/train/history?sort=Oldest\"").And.Contain("<option value=\"Oldest\" selected");
        (await PageAsync("/train/history?sort=Longest")).Should().Contain("href=\"/train/history?sort=Longest&page=2\"").And.NotContain("February 2026");
        (await PageAsync("/train/history?sort=Tallest")).Should().Contain("<option value=\"Newest\" selected", "an unknown order is the usual one");
    }

    [Fact]
    public async Task Your_foods_are_searched_sorted_and_paged()
    {
        var (client, userId) = await app.SignedInUserAsync();
        await using var s = new UserScope(fixture, userId);
        FoodItem Food(string name, decimal kcal, decimal protein, string? barcode = null) =>
            new() { Name = name, OwnerUserId = userId, Source = FoodSource.Manual, KcalPer100g = kcal, ProteinPer100g = protein, Barcode = barcode };
        s.Db.FoodItems.AddRange(Food("Ябълков пай", 300, 3), Food("Айран 2%", 40, 9, "3800065402026"), Food("Леща яхния", 120, 7));
        await s.Db.SaveChangesAsync();
        async Task<List<string>> NamesAsync(string? search, FoodSort sort = FoodSort.Name) =>
            (await s.OwnFoods.ListAsync(search, sort, 1, default)).Items.Select(f => f.Name).ToList();

        (await NamesAsync(null)).Should().Equal("Айран 2%", "Леща яхния", "Ябълков пай");
        (await NamesAsync(null, FoodSort.Newest)).Should().Equal("Леща яхния", "Айран 2%", "Ябълков пай");
        (await NamesAsync(null, FoodSort.MostEnergy)).Should().Equal("Ябълков пай", "Леща яхния", "Айран 2%");
        (await NamesAsync(null, FoodSort.MostProtein)).Should().Equal("Айран 2%", "Леща яхния", "Ябълков пай");
        (await NamesAsync("ЯХНИЯ леща")).Should().Equal("Леща яхния");
        (await NamesAsync("380006")).Should().Equal("Айран 2%");
        (await NamesAsync("2%")).Should().Equal("Айран 2%");

        s.Db.FoodItems.AddRange(Enumerable.Range(1, OwnFoodService.PageSize).Select(i => Food($"Супа {i:00}", 50, 2)));
        await s.Db.SaveChangesAsync();
        async Task<string> PageAsync(string path) => WebUtility.HtmlDecode(await client.GetStringAsync(path));
        (await PageAsync("/settings/foods")).Should().Contain("53 foods").And.Contain("Page 1 of 2").And.NotContain("Ябълков пай");
        (await PageAsync("/settings/foods?page=2")).Should().Contain("Ябълков пай");
        (await PageAsync("/settings/foods?q=супа&sort=MostEnergy")).Should().Contain("50 foods").And.NotContain("class=\"pager\"").And.Contain("value=\"супа\"");
        (await PageAsync("/settings/foods?q=боза")).Should().Contain("No food matches.").And.NotContain("No foods of your own yet");
    }

    [Fact]
    public async Task The_accounts_are_searched_filtered_by_role_sorted_and_paged()
    {
        var tag = Tag();
        await using var db = fixture.CreateContext(null);
        var ids = new List<string>();
        for (var i = 1; i <= UserList.PageSize + 1; i++)
        {
            var id = await fixture.CreateUserAsync();
            var (email, name) = ($"{tag}.{i:00}@test.local", $"Person {tag} {99 - i:00}");
            await db.Users.Where(u => u.Id == id).ExecuteUpdateAsync(u => u.SetProperty(x => x.Email, email));
            await db.Profiles.IgnoreQueryFilters().Where(p => p.UserId == id).ExecuteUpdateAsync(p => p.SetProperty(x => x.DisplayName, name));
            ids.Add(id);
        }

        var trainerRole = await db.Roles.SingleAsync(r => r.Name == AppRoles.Trainer);
        db.UserRoles.Add(new() { UserId = ids[4], RoleId = trainerRole.Id });
        db.Feedback.AddRange(new Feedback { ClientId = Guid.NewGuid(), UserId = ids[7], Message = "older", CreatedAt = Start }, new Feedback { ClientId = Guid.NewGuid(), UserId = ids[2], Message = "newer", CreatedAt = Start.AddDays(1) });
        await db.SaveChangesAsync();
        using var scope = app.Services.CreateScope();
        var accounts = scope.ServiceProvider.GetRequiredService<UserList>();
        async Task<List<string>> IdsAsync(UserQuery query, int page = 1) => (await accounts.ListAsync(query, page, default)).Items.Select(u => u.Id).ToList();

        var first = await accounts.ListAsync(new UserQuery(tag), 1, default);
        (first.Total, first.Pages, first.Items.Count).Should().Be((26, 2, 25));
        first.Items.Select(u => u.Id).Concat(await IdsAsync(new UserQuery(tag), 2)).Should().Equal(ids);
        (await IdsAsync(new UserQuery(tag, Sort: UserSort.Name), 2)).Should().Equal(ids[0]);
        (await IdsAsync(new UserQuery(tag, Sort: UserSort.LatestReport))).Take(2).Should().Equal(ids[2], ids[7]);
        (await IdsAsync(new UserQuery($"person {tag}.03"))).Should().Equal([ids[2]], "one word is in the name and the other in the email");
        (await IdsAsync(new UserQuery($"{tag}_03"))).Should().BeEmpty("_ is what it looks like");

        var trainer = (await accounts.ListAsync(new UserQuery(tag, UserRoleFilter.Trainers), 1, default)).Items.Should().ContainSingle().Subject;
        (trainer.Id, trainer.Trainer, trainer.Dev, trainer.InviteNote).Should().Be((ids[4], true, false, null));
        (await IdsAsync(new UserQuery(tag, UserRoleFilter.Administrators))).Should().BeEmpty();
    }

    [Fact]
    public async Task After_an_action_the_accounts_are_shown_as_they_were_and_never_another_site()
    {
        var admin = await AdminTests.UnlockedDevAsync(app);
        var userId = await fixture.CreateUserAsync();
        var token = await AppFactory.TokenAsync(admin, "/admin/users");
        async Task<string?> AfterAsync(string from)
        {
            var request = new HttpRequestMessage(HttpMethod.Post, $"/admin/users/{userId}/trainer")
            {
                Content = new FormUrlEncodedContent(new Dictionary<string, string> { ["__RequestVerificationToken"] = token, ["granted"] = "true" }),
            };
            request.Headers.Referrer = new Uri(from);
            return (await admin.SendAsync(request)).Headers.Location?.ToString();
        }

        (await AfterAsync("https://localhost/admin/users?q=ivan&page=2")).Should().Be("/admin/users?q=ivan&page=2");
        (await AfterAsync("https://localhost/admin?x=1")).Should().Be("/admin/users");
        (await AfterAsync("https://evil.example/admin/users?q=1")).Should().StartWith("/admin/users");
    }

    [Fact]
    public async Task The_audit_log_reaches_back_past_its_first_page()
    {
        var admin = await AdminTests.UnlockedDevAsync(app);
        await using var db = fixture.CreateContext(null);
        var tag = Tag();
        db.AdminAudit.AddRange(Enumerable.Range(0, AdminAuditLog.PageSize).Select(i => new AdminAudit { At = Start.AddMinutes(i), Via = AdminVia.Cli, Action = "test", Target = $"{tag}-{i:00}" }));
        await db.SaveChangesAsync();

        (await admin.GetStringAsync("/admin/audit")).Should().Contain("href=\"/admin/audit?page=2\"").And.NotContain($"{tag}-00");
        (await admin.GetStringAsync("/admin/audit?page=99")).Should().Contain($"{tag}-00").And.Contain("rel=\"prev\"");
    }

    [Fact]
    public async Task The_food_search_shows_more_when_asked_up_to_a_limit()
    {
        var tag = Tag();
        var (client, userId) = await app.SignedInUserAsync();
        await using (var db = fixture.CreateContext(userId))
        {
            db.FoodItems.AddRange(Enumerable.Range(1, 130).Select(i => new FoodItem { Name = $"{tag} {i:000}", Source = FoodSource.Reference, KcalPer100g = 100 }));
            await db.SaveChangesAsync();
        }

        async Task<(int Shown, bool More)> SearchAsync(string rest)
        {
            var html = await client.GetStringAsync($"/food/add?tab=search&q={tag}{rest}");
            return (html.Split("action=\"/food/log-item\"").Length - 1, html.Contains("data-more"));
        }

        (await SearchAsync("")).Should().Be((20, true));
        (await SearchAsync("&show=60")).Should().Be((60, true));
        (await SearchAsync("&show=100")).Should().Be((100, false));
        (await SearchAsync("&show=100000")).Should().Be((100, false), "the address can't ask for the whole database");
    }

    [Fact]
    public void Addresses_leave_out_what_was_not_chosen()
    {
        ListUrls.For("/settings/foods", 1, ("q", ""), ("sort", ListUrls.Sort(FoodSort.Name))).Should().Be("/settings/foods");
        ListUrls.For("/settings/foods", 3, ("q", "кисело мляко & 2%"), ("sort", ListUrls.Sort(FoodSort.Newest))).Should()
            .Be("/settings/foods" + QueryString.Create(new Dictionary<string, string?> { ["q"] = "кисело мляко & 2%", ["sort"] = "Newest", ["page"] = "3" }));
    }
}
