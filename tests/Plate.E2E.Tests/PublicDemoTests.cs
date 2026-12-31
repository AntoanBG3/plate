using System.Diagnostics;
using FluentAssertions;

namespace Plate.E2E.Tests;

public class PublicDemoTests(E2EFixture app) : IClassFixture<E2EFixture>
{
    [Theory]
    [InlineData(E2EFixture.Chromium, 390)]
    [InlineData(E2EFixture.WebKit, 320)]
    public async Task Sample_changes_stay_in_the_tab_and_reset_on_reload(string browser, int width)
    {
        var temp = Directory.CreateTempSubdirectory("plate-demo-");
        try
        {
            var output = Path.Combine(temp.FullName, "site");
            var builder = Path.GetFullPath("../../../../../tools/build-demo.mjs", AppContext.BaseDirectory);
            using var build = Process.Start(new ProcessStartInfo("node") { ArgumentList = { builder, output } })!;
            await build.WaitForExitAsync();
            build.ExitCode.Should().Be(0);
            Directory.GetFiles(output).Select(Path.GetFileName).Should().BeEquivalentTo(
                ".nojekyll", "LICENSE", "app.css", "tokens.css", "icon-192.png", "preview.jpg", "demo.css", "demo.js", "index.html");

            await using var phone = await app.PhoneAsync(browser, width);
            var page = phone.Page;
            var requests = new List<string>();
            page.Request += (_, request) => requests.Add(request.Url);
            var url = new Uri(Path.Combine(output, "index.html")).AbsoluteUri;
            await page.GotoAsync(url);
            await page.ClickAsync("main [data-go=train]");
            await page.FillAsync("input[data-set='0'][data-field=kg]", "67.5");
            await page.ClickAsync("[data-toggle='0']");
            (await page.InnerTextAsync("#clock")).Should().Contain("Rest");
            await page.ClickAsync("nav [data-go=progress]");
            (await page.InnerTextAsync("main")).Should().Contain("540 kg");
            await page.ClickAsync("nav [data-go=food]");
            await page.FillAsync("#portions", "0.5");
            await page.ClickAsync("#add");
            (await page.InnerTextAsync("main")).Should().Contain("1380 / 2200");

            (await ListLineTests.CheckAsync(phone, "the demo's food")).Should().BePositive();

            await page.ClickAsync("nav [data-go=settings]");
            (await ListLineTests.CheckAsync(phone, "the demo's settings")).Should().BePositive();
            await page.ClickAsync("#language");
            await page.ClickAsync("nav [data-go=food]");
            (await page.EvaluateAsync<bool>("document.documentElement.scrollWidth <= innerWidth")).Should().BeTrue();

            await page.ClickAsync("#reset");
            await page.WaitForSelectorAsync("main [data-go=train]");
            (await page.InnerTextAsync("main")).Should().Contain("1110 / 2200").And.Contain("0 / 6");
            requests.Should().OnlyContain(address => address.StartsWith("file:"));
        }
        finally
        {
            temp.Delete(true);
        }
    }
}
