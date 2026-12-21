using System.Net;
using System.Text.RegularExpressions;
using Autobots.Web.Services;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;

namespace Autobots.Web.Tests;

public sealed partial class ScreenPagesTests : IDisposable
{
    private readonly FakeApiClient _api = new()
    {
        Me = new AccountInfo(Guid.NewGuid(), "a@example.com", "Ada"),
        Spaces = [new SpaceInfo(Guid.NewGuid(), "Home", "personal", "owner")],
    };

    private readonly FakeScreenApiClient _screens = new();
    private readonly WebApplicationFactory<Program> _factory;
    private readonly Guid _botId = Guid.NewGuid();

    public ScreenPagesTests()
    {
        _factory = new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
            builder.ConfigureTestServices(services =>
            {
                services.AddShellFakes();
                services.AddScoped<IApiClient>(_ => _api);
                services.AddScoped<IScreenApiClient>(_ => _screens);
            }));
    }

    public void Dispose() => _factory.Dispose();

    private HttpClient Client() => _factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false, HandleCookies = false });

    private static async Task<string> BodyAsync(HttpResponseMessage response) =>
        await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);

    [Fact]
    public async Task The_page_shows_the_screen_of_the_bot_with_a_take_control_button()
    {
        _screens.Screen = new ScreenInfo(false, "/novnc/session/view/123.abc/embed.html?view_only=true&path=websockify");
        using var response = await Client().GetAsync($"/bots/{_botId}/screen", TestContext.Current.CancellationToken);

        var body = await BodyAsync(response);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains("/novnc/session/view/123.abc/embed.html", body, StringComparison.Ordinal);
        Assert.Contains("Take control", body, StringComparison.Ordinal);
        Assert.DoesNotContain("Give back", body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_control_screen_shows_give_back_and_a_renew_heartbeat()
    {
        _screens.Screen = new ScreenInfo(true, "/novnc/session/control/123.abc/embed.html?view_only=false&path=websockify");
        using var response = await Client().GetAsync($"/bots/{_botId}/screen", TestContext.Current.CancellationToken);

        var body = await BodyAsync(response);
        Assert.Contains("Give back", body, StringComparison.Ordinal);
        Assert.Contains($"/bots/{_botId}/screen/renew", body, StringComparison.Ordinal);
        Assert.DoesNotContain("Take control", body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_panel_shows_the_frame_when_the_computer_runs_and_the_off_text_when_it_does_not()
    {
        _screens.Screen = new ScreenInfo(false, "/novnc/session/view/123.abc/embed.html?view_only=true&path=websockify");
        var running = await BodyAsync(await Client().GetAsync($"/bots/{_botId}/screen/panel", TestContext.Current.CancellationToken));
        Assert.Contains("<iframe", running, StringComparison.Ordinal);
        Assert.Contains($"/bots/{_botId}/screen\"", running, StringComparison.Ordinal);

        _screens.ComputerOff = true;
        var off = await BodyAsync(await Client().GetAsync($"/bots/{_botId}/screen/panel", TestContext.Current.CancellationToken));
        Assert.Contains("The computer is off.", off, StringComparison.Ordinal);
        Assert.DoesNotContain("<iframe", off, StringComparison.Ordinal);
        Assert.DoesNotContain(_screens.Calls, c => c.StartsWith("get", StringComparison.Ordinal) && c.EndsWith("wake=True", StringComparison.Ordinal));
    }

    [Fact]
    public async Task The_shell_tab_offers_open_shell_without_control_and_the_terminal_with_it()
    {
        _screens.Screen = new ScreenInfo(false, "/novnc/session/view/123.abc/embed.html?view_only=true&path=websockify");
        var without = await BodyAsync(await Client().GetAsync($"/bots/{_botId}/screen?tab=shell", TestContext.Current.CancellationToken));
        Assert.Contains("Open shell", without, StringComparison.Ordinal);
        Assert.Contains($"/bots/{_botId}/screen/takeover?then=shell", without, StringComparison.Ordinal);
        Assert.DoesNotContain("data-terminal-url", without, StringComparison.Ordinal);

        _screens.Screen = new ScreenInfo(true, "/novnc/session/control/123.abc/embed.html?view_only=false&path=websockify");
        var with = await BodyAsync(await Client().GetAsync($"/bots/{_botId}/screen?tab=shell", TestContext.Current.CancellationToken));
        Assert.Contains($"data-terminal-url=\"/bots/{_botId}/screen/terminal\"", with, StringComparison.Ordinal);
        Assert.DoesNotContain("Open shell", with, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_missing_screen_shows_the_error_and_no_frame()
    {
        _screens.GetError = "This computer has no screen.";
        using var response = await Client().GetAsync($"/bots/{_botId}/screen", TestContext.Current.CancellationToken);

        var body = await BodyAsync(response);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains("This computer has no screen.", body, StringComparison.Ordinal);
        Assert.DoesNotContain("<iframe", body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Take_control_and_release_call_the_api_and_go_back_to_the_page()
    {
        _screens.Screen = new ScreenInfo(true, "/novnc/session/control/123.abc/embed.html");
        using var taken = await PostFormAsync($"/bots/{_botId}/screen/takeover");
        Assert.Equal(HttpStatusCode.Redirect, taken.StatusCode);
        Assert.Equal($"/bots/{_botId}/screen", taken.Headers.Location?.OriginalString);

        using var released = await PostFormAsync($"/bots/{_botId}/screen/release");
        Assert.Equal(HttpStatusCode.Redirect, released.StatusCode);
        var changes = _screens.Calls.Where(c => c.StartsWith("takeover", StringComparison.Ordinal) || c.StartsWith("release", StringComparison.Ordinal));
        Assert.Equal([$"takeover {_botId}", $"release {_botId}"], changes);
    }

    [Fact]
    public async Task A_failed_take_control_goes_back_with_the_error()
    {
        _screens.Screen = new ScreenInfo(false, "/novnc/session/view/123.abc/embed.html");
        _screens.ChangeError = "Another person is controlling this screen.";
        using var response = await PostFormAsync($"/bots/{_botId}/screen/takeover");

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Contains("error=Another%20person%20is%20controlling%20this%20screen.", response.Headers.Location?.OriginalString ?? "", StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_terminal_takes_control_before_it_opens_the_shell()
    {
        _screens.Screen = new ScreenInfo(true, "/novnc/session/control/123.abc/embed.html");
        using var response = await PostFormAsync($"/bots/{_botId}/screen/terminal");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await BodyAsync(response);
        Assert.Contains("control/123.abc", body, StringComparison.Ordinal);
        var changes = _screens.Calls.Where(c => c.StartsWith("takeover", StringComparison.Ordinal) || c.StartsWith("terminal", StringComparison.Ordinal));
        Assert.Equal([$"takeover {_botId}", $"terminal {_botId}"], changes);
    }

    [Fact]
    public async Task A_terminal_that_cannot_take_control_answers_409_with_the_error()
    {
        _screens.Screen = new ScreenInfo(true, "/novnc/session/control/123.abc/embed.html");
        _screens.ChangeError = "Another person is controlling this screen.";
        using var response = await PostFormAsync($"/bots/{_botId}/screen/terminal");

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Contains("Another person is controlling this screen.", await BodyAsync(response), StringComparison.Ordinal);
        Assert.DoesNotContain(_screens.Calls, c => c.StartsWith("terminal", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Give_back_releases_control_and_answers_204()
    {
        _screens.Screen = new ScreenInfo(true, "/novnc/session/control/123.abc/embed.html");
        using var response = await PostFormAsync($"/bots/{_botId}/screen/give-back");

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.Contains($"release {_botId}", _screens.Calls, StringComparer.Ordinal);
    }

    [Fact]
    public async Task The_page_sends_a_signed_out_visitor_to_sign_in()
    {
        _api.Me = null;
        using var response = await Client().GetAsync($"/bots/{_botId}/screen", TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Equal("/sign-in", response.Headers.Location?.OriginalString);
    }

    private async Task<HttpResponseMessage> PostFormAsync(string path)
    {
        var client = Client();
        using var page = await client.GetAsync($"/bots/{_botId}/screen", TestContext.Current.CancellationToken);
        var body = await BodyAsync(page);
        var fields = new Dictionary<string, string> { ["__RequestVerificationToken"] = TokenPattern().Match(body).Groups[1].Value };
        var cookie = page.Headers.GetValues("Set-Cookie").First(c => c.Contains(".AspNetCore.Antiforgery", StringComparison.Ordinal)).Split(';')[0];
        using var request = new HttpRequestMessage(HttpMethod.Post, path) { Content = new FormUrlEncodedContent(fields) };
        request.Headers.Add("Cookie", cookie);
        return await client.SendAsync(request, TestContext.Current.CancellationToken);
    }

    [GeneratedRegex("name=\"__RequestVerificationToken\"[^>]*value=\"([^\"]+)\"")]
    private static partial Regex TokenPattern();
}
