using System.Net;
using FluentAssertions;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Plate.Web.Cli;

namespace Plate.Web.Tests;

public class SelfHostingTests(PostgresFixture db) : IClassFixture<PostgresFixture>
{
    [Theory]
    [InlineData("http://localhost:8888", false)]
    [InlineData("https://gym.example.org:8443/", true)]
    public async Task One_address_configures_links_sign_in_and_host_filtering(string address, bool secure)
    {
        using var app = new AppFactory(db, settings: new Dictionary<string, string?>
        {
            ["Plate:PublicUrl"] = address,
            ["Plate:TimeZone"] = "Europe/London",
            ["ReverseProxy:KnownProxies"] = "192.0.2.1",
        });
        var origin = new Uri(address);
        var options = AppFactory.HttpsClientOptions;
        options.BaseAddress = origin;
        using var client = app.CreateClient(options);
        var (email, password) = await app.CreateUserAsync();
        var prefix = secure ? "__Host-gym" : "plate.8888";
        var form = await client.GetAsync("/account/login");
        form.Headers.GetValues("Set-Cookie").Should().Contain(c => c.StartsWith(prefix + ".af="));
        var login = await AppFactory.LoginAsync(client, email, password);
        login.Headers.GetValues("Set-Cookie").Should().Contain(c => c.StartsWith(prefix + ".auth=") && c.Contains("; secure", StringComparison.OrdinalIgnoreCase) == secure);
        (await client.GetAsync("/today")).StatusCode.Should().Be(HttpStatusCode.OK);
        (await client.GetAsync("https://other.example.org/account/login")).StatusCode.Should().Be(HttpStatusCode.BadRequest);

        var services = app.Services;
        services.GetRequiredService<IOptions<IdentityPasskeyOptions>>().Value.ServerDomain.Should().Be(origin.Host);
        var forwarded = services.GetRequiredService<IOptions<ForwardedHeadersOptions>>().Value;
        forwarded.ForwardedForHeaderName.Should().Be("X-Forwarded-For");
        forwarded.KnownProxies.Should().Equal(IPAddress.Parse("192.0.2.1"));
        using var output = new StringWriter();
        (await InviteCommand.RunAsync(services, ["invite", "create"], output)).Should().Be(0);
        output.ToString().Should().Contain(address.TrimEnd('/') + "/join/");

        await using var context = db.CreateContext(null);
        var user = await context.Users.SingleAsync(u => u.Email == email);
        (await context.Profiles.IgnoreQueryFilters().SingleAsync(p => p.UserId == user.Id)).TimeZoneId.Should().Be("Europe/London");
    }

    [Fact]
    public void Without_a_known_proxy_nobody_can_forward_an_address()
    {
        using var app = new AppFactory(db, settings: new Dictionary<string, string?> { ["ReverseProxy:KnownProxies"] = "" });
        app.Services.GetRequiredService<IOptions<ForwardedHeadersOptions>>().Value.ForwardedHeaders.Should().Be(ForwardedHeaders.None);
    }

    [Fact]
    public void An_unknown_time_zone_stops_startup()
    {
        using var app = new AppFactory(db, settings: new Dictionary<string, string?> { ["Plate:TimeZone"] = "Europe/Atlantis" });
        var start = () => app.Services;
        start.Should().Throw<InvalidOperationException>().WithMessage("*Plate:TimeZone*");
    }

    [Theory]
    [InlineData("http://gym.example.org")]
    [InlineData("https://gym.example.org/plate")]
    [InlineData("https://user@gym.example.org")]
    [InlineData("https://gym.example.org?query")]
    public void Invalid_public_addresses_stop_startup(string address)
    {
        using var app = new AppFactory(db, settings: new Dictionary<string, string?> { ["Plate:PublicUrl"] = address });
        var start = () => app.Services;
        start.Should().Throw<InvalidOperationException>().WithMessage("*Plate:PublicUrl*");
    }
}
