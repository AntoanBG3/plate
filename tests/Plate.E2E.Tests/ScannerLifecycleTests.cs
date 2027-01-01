using FluentAssertions;
using Microsoft.Playwright;

namespace Plate.E2E.Tests;

public class ScannerLifecycleTests(E2EFixture app) : IClassFixture<E2EFixture>
{
    [Theory]
    [InlineData(E2EFixture.Chromium)]
    [InlineData(E2EFixture.WebKit)]
    public async Task The_scan_shortcut_starts_the_camera_and_back_reveals_the_methods(string browser)
    {
        await using var phone = await app.SignedInPhoneAsync(browser);
        await phone.GoAsync("/food");
        await phone.Page.EvaluateAsync("""
            () => {
                const probe = window.cameraProbe = { starts: 0, stops: 0 };
                HTMLVideoElement.prototype.play = async () => {};
                MediaDevices.prototype.getUserMedia = async () => {
                    probe.starts++;
                    const stream = new MediaStream();
                    stream.getTracks = () => [{ stop() { probe.stops++; } }];
                    return stream;
                };
            }
            """);

        await phone.TapAsync("#meal-breakfast .fd-add");
        await phone.NavigateByAsync(() => phone.TapAsync("#add-sheet-breakfast a[href*='tab=barcode']"));
        var barcode = phone.Page.Url;
        barcode.Should().Contain("meal=Breakfast").And.Contain("tab=barcode");
        var scanner = phone.Page.Locator("#scanner");
        (await scanner.IsVisibleAsync()).Should().BeTrue();
        (await phone.Page.EvaluateAsync<int>("cameraProbe.starts")).Should().Be(1);

        await phone.Page.GoBackAsync();
        await scanner.WaitForAsync(new() { State = WaitForSelectorState.Hidden });
        phone.Page.Url.Should().Be(barcode);
        (await phone.Page.EvaluateAsync<int>("cameraProbe.stops")).Should().Be(1);
        (await phone.Page.Locator("#code").IsVisibleAsync()).Should().BeTrue();

        await phone.TapAsync("[data-start]");
        await phone.TapAsync("#scanner [data-sheet-close]");
        await scanner.WaitForAsync(new() { State = WaitForSelectorState.Hidden });
        (await phone.Page.EvaluateAsync<int>("cameraProbe.stops")).Should().Be(2);

        await phone.NavigateByAsync(() => phone.TapAsync(".mode-tabs a[href*='tab=search']"));
        phone.Page.Url.Should().Contain("meal=Breakfast").And.Contain("tab=search");
        (await phone.Page.Locator(".fa-search input[name=q]:focus").CountAsync()).Should().Be(1);
        await phone.NavigateByAsync(() => phone.Page.GoBackAsync());
        new Uri(phone.Page.Url).AbsolutePath.Should().Be("/food");
        phone.ShouldHaveNoErrors();
    }

    [Theory]
    [InlineData(E2EFixture.Chromium, false)]
    [InlineData(E2EFixture.WebKit, true)]
    public async Task Delayed_camera_permission_after_teardown_stops_every_track(string browser, bool navigate)
    {
        await using var phone = await app.SignedInPhoneAsync(browser);
        await phone.GoAsync("/food/add?meal=Lunch&tab=barcode");
        await phone.Page.EvaluateAsync("""
            () => {
                const probe = window.cameraProbe = { stops: 0, plays: 0 };
                const stream = new MediaStream();
                stream.getTracks = () => [1, 2].map(() => ({ stop() { probe.stops++; } }));
                document.querySelector('#scanner video').play = async () => { probe.plays++; };
                // On the prototype: WebKit keeps the navigator.mediaDevices wrapper only while something listens for
                // devicechange, so a stub set on the instance is lost with it at the next garbage collection.
                Object.defineProperty(MediaDevices.prototype, 'getUserMedia', {
                    value: () => new Promise(resolve => { probe.grant = () => resolve(stream); })
                });
            }
            """);
        // The permission prompt is controlled by the probe, so exercise the delegated click directly.
        await phone.Page.Locator("[data-start]").EvaluateAsync("button => button.click()");
        await phone.Page.WaitForFunctionAsync("() => !!window.cameraProbe.grant", null, new() { Timeout = 5000 });

        if (navigate)
        {
            await phone.NavigateByAsync(() => phone.Page.EvaluateAsync("() => window.gymNav('/food')"));
            new Uri(phone.Page.Url).AbsolutePath.Should().Be("/food");
        }
        else
        {
            await phone.TapAsync("#scanner [data-sheet-close]");
            await phone.Page.Locator("#scanner").WaitForAsync(new() { State = WaitForSelectorState.Hidden });
        }

        var counters = await phone.Page.EvaluateAsync<int[]>("""
            async () => {
                const probe = window.cameraProbe;
                probe.grant();
                await new Promise(resolve => setTimeout(resolve, 0));
                return [probe.stops, probe.plays];
            }
            """);
        counters.Should().Equal(2, 0);
        phone.ShouldHaveNoErrors();
    }
}
