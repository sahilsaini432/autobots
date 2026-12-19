using System.Net;
using System.Text.RegularExpressions;
using Autobots.Web.Services;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;

namespace Autobots.Web.Tests;

public sealed partial class RoutinePagesTests : IDisposable
{
    private readonly FakeApiClient _api = new()
    {
        Me = new AccountInfo(Guid.NewGuid(), "a@example.com", "Ada"),
        Spaces = [new SpaceInfo(Guid.NewGuid(), "Home", "personal", "owner")],
    };

    private readonly FakeBotApiClient _bots = new();
    private readonly FakeRoutineApiClient _routines = new();
    private readonly WebApplicationFactory<Program> _factory;
    private readonly BotInfo _bot = new(Guid.NewGuid(), "Helper", "", "", "blue");

    public RoutinePagesTests()
    {
        _bots.Bots.Add(_bot);
        _factory = new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
            builder.ConfigureTestServices(services =>
            {
                services.AddShellFakes();
                services.AddScoped<IApiClient>(_ => _api);
                services.AddScoped<IBotApiClient>(_ => _bots);
                services.AddScoped<IRoutineApiClient>(_ => _routines);
            }));
    }

    public void Dispose() => _factory.Dispose();

    private HttpClient Client() => _factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false, HandleCookies = false });

    private static async Task<string> BodyAsync(HttpResponseMessage response) =>
        await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);

    [Fact]
    public async Task The_page_lists_routines_with_their_state_and_shows_no_ids()
    {
        var routine = new RoutineInfo(Guid.NewGuid(), _bot.Id, "Clock", "Say the time", "* * * * *", true, null, null);
        _routines.Routines.Add(routine);
        using var response = await Client().GetAsync("/routines", TestContext.Current.CancellationToken);

        var body = await BodyAsync(response);
        Assert.Contains("Clock", body, StringComparison.Ordinal);
        Assert.Contains("Helper", body, StringComparison.Ordinal);
        Assert.Contains("Paused", body, StringComparison.Ordinal);
        Assert.Contains($"/routines/{routine.Id}/resume", body, StringComparison.Ordinal);
        Assert.DoesNotContain($">{routine.Id}<", body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Creating_a_routine_calls_the_api_and_a_failed_create_keeps_the_input()
    {
        using var created = await PostFormAsync("/routines", new() { ["botId"] = _bot.Id.ToString(), ["name"] = " Clock ", ["prompt"] = "Say the time", ["cron"] = "* * * * *" });
        Assert.Equal(HttpStatusCode.Redirect, created.StatusCode);
        Assert.Equal($"create {_bot.Id} Clock * * * * *", Assert.Single(_routines.Calls));

        _routines.CreateError = "The schedule is not a valid cron expression with five fields.";
        using var failed = await PostFormAsync("/routines", new() { ["botId"] = _bot.Id.ToString(), ["name"] = "Keep me", ["prompt"] = "x", ["cron"] = "bad" });
        Assert.Equal(HttpStatusCode.OK, failed.StatusCode);
        var body = await BodyAsync(failed);
        Assert.Contains("not a valid cron expression", body, StringComparison.Ordinal);
        Assert.Contains("Keep me", body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Pause_resume_and_delete_call_the_api_and_an_unknown_routine_is_not_found()
    {
        var routine = new RoutineInfo(Guid.NewGuid(), _bot.Id, "Clock", "Say the time", "* * * * *", false, null, null);
        _routines.Routines.Add(routine);

        using var paused = await PostFormAsync($"/routines/{routine.Id}/pause", []);
        Assert.Equal(HttpStatusCode.Redirect, paused.StatusCode);
        Assert.True(_routines.Routines[0].Paused);

        using var resumed = await PostFormAsync($"/routines/{routine.Id}/resume", []);
        Assert.Equal(HttpStatusCode.Redirect, resumed.StatusCode);
        Assert.False(_routines.Routines[0].Paused);

        using var deleted = await PostFormAsync($"/routines/{routine.Id}/delete", []);
        Assert.Equal(HttpStatusCode.Redirect, deleted.StatusCode);
        Assert.Empty(_routines.Routines);

        using var missing = await PostFormAsync($"/routines/{Guid.NewGuid()}/pause", []);
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
    }

    [Fact]
    public async Task The_page_sends_a_signed_out_visitor_to_sign_in()
    {
        _api.Me = null;
        using var response = await Client().GetAsync("/routines", TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Equal("/sign-in", response.Headers.Location?.OriginalString);
    }

    private async Task<HttpResponseMessage> PostFormAsync(string path, Dictionary<string, string> fields)
    {
        var client = Client();
        using var page = await client.GetAsync("/routines", TestContext.Current.CancellationToken);
        var body = await BodyAsync(page);
        fields["__RequestVerificationToken"] = TokenPattern().Match(body).Groups[1].Value;
        var cookie = page.Headers.GetValues("Set-Cookie").First(c => c.Contains(".AspNetCore.Antiforgery", StringComparison.Ordinal)).Split(';')[0];
        using var request = new HttpRequestMessage(HttpMethod.Post, path) { Content = new FormUrlEncodedContent(fields) };
        request.Headers.Add("Cookie", cookie);
        return await client.SendAsync(request, TestContext.Current.CancellationToken);
    }

    [GeneratedRegex("name=\"__RequestVerificationToken\"[^>]*value=\"([^\"]+)\"")]
    private static partial Regex TokenPattern();
}
