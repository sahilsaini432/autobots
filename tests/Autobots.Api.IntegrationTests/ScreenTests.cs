using System.Net;
using System.Net.Http.Headers;
using Autobots.Serialization;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.EntityFrameworkCore;
using Newtonsoft.Json.Linq;

namespace Autobots.Api.IntegrationTests;

[Collection(ApiTestGroup.Name)]
public sealed class ScreenTests(ApiFixture api)
{
    private const string InternalSecret = "test-screen-secret";

    private async Task<(HttpClient Client, string SpaceId, string BotId)> NewBotAsync()
    {
        api.Sandbox.Reset();
        var (client, _, _) = await TestAccounts.SignUpAsync(api);
        var spaceId = (await client.GetTokenAsync("/api/spaces")).Items().First().Prop("id").Str()!;
        var bot = await client.PostJsonAsync($"/api/spaces/{spaceId}/bots", new { name = "Screen Bot", instructions = "Be brief.", color = "blue", usesComputer = true });
        var botId = (await bot.Content.ReadTokenAsync()).Prop("id").Str()!;
        return (client, spaceId, botId);
    }

    private HttpClient InternalClient()
    {
        var client = api.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", InternalSecret);
        return client;
    }

    [Fact]
    public async Task The_view_url_of_a_bot_maps_through_the_internal_check_and_a_tampered_token_is_refused()
    {
        var (client, spaceId, botId) = await NewBotAsync();

        var url = (await client.GetTokenAsync($"/api/spaces/{spaceId}/bots/{botId}/screen/url")).Prop("url").Str()!;
        Assert.Contains("/novnc/session/view/", url, StringComparison.Ordinal);
        Assert.False((await client.GetTokenAsync($"/api/spaces/{spaceId}/bots/{botId}/screen/url")).Prop("interactive").Bool());

        var internalClient = InternalClient();
        var path = url.Split('?')[0];

        // The page path maps to the embed page of the gateway.
        var page = await internalClient.PostJsonAsync("/api/internal/screen-target", new { path, query = "view_only=true" });
        Assert.Equal(HttpStatusCode.OK, page.StatusCode);
        Assert.Equal("http://127.0.0.1:6080/embed.html?view_only=true", (await page.Content.ReadTokenAsync()).Prop("url").Str());

        // The websockify path maps to the nested socket URL, so the VNC token stays server-side.
        var socketPath = path[..path.LastIndexOf('/')] + "/websockify";
        var socket = await internalClient.PostJsonAsync("/api/internal/screen-target", new { path = socketPath, query = (string?)null });
        Assert.Equal(HttpStatusCode.OK, socket.StatusCode);
        Assert.Equal("http://127.0.0.1:6080/websockify?token=view-token", (await socket.Content.ReadTokenAsync()).Prop("url").Str());

        // A tampered token is refused, and so is a request without the bearer secret.
        var lastSlash = path.LastIndexOf('/');
        var lastDot = path.LastIndexOf('.', lastSlash);
        var broken = path[..lastDot] + "x" + path[lastDot..];
        var refused = await internalClient.PostJsonAsync("/api/internal/screen-target", new { path = broken, query = (string?)null });
        Assert.Equal(HttpStatusCode.Forbidden, refused.StatusCode);

        var anonymous = api.CreateClient();
        var noSecret = await anonymous.PostJsonAsync("/api/internal/screen-target", new { path, query = (string?)null });
        Assert.Equal(HttpStatusCode.Unauthorized, noSecret.StatusCode);
    }

    [Fact]
    public async Task One_account_controls_the_screen_and_another_account_is_refused_until_it_gives_it_back()
    {
        var (alice, spaceId, botId) = await NewBotAsync();

        // Bob joins the space of Alice so the space policy lets him ask for the screen.
        var (bob, _, bobId) = await TestAccounts.SignUpAsync(api);
        await using (var scope = api.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<Autobots.Data.Persistence.AutobotsDbContext>();
            db.SpaceMembers.Add(new Autobots.Data.Entities.SpaceMember { SpaceId = Guid.Parse(spaceId), AccountId = Guid.Parse(bobId), Role = "member" });
            await db.SaveChangesAsync();
        }

        var takeover = await alice.PostJsonAsync($"/api/spaces/{spaceId}/bots/{botId}/screen/takeover", null);
        Assert.Equal(HttpStatusCode.OK, takeover.StatusCode);
        var control = await takeover.Content.ReadTokenAsync();
        Assert.Contains("/novnc/session/control/", control.Prop("url").Str(), StringComparison.Ordinal);
        Assert.True(control.Prop("interactive").Bool());

        // The screen runs in control mode with the lease id as its control token.
        var (_, interactive, controlToken) = api.Sandbox.Modes[^1];
        Assert.True(interactive);
        Assert.Matches("^[0-9a-f]{32}$", controlToken);

        // Another account cannot take the screen while the lease is fresh.
        var stolen = await bob.PostJsonAsync($"/api/spaces/{spaceId}/bots/{botId}/screen/takeover", null);
        Assert.Equal(HttpStatusCode.Conflict, stolen.StatusCode);

        // The control path passes the internal check while the lease is held.
        var internalClient = InternalClient();
        var controlPath = control.Prop("url").Str()!.Split('?')[0];
        var held = await internalClient.PostJsonAsync("/api/internal/screen-target", new { path = controlPath, query = (string?)null });
        Assert.Equal(HttpStatusCode.OK, held.StatusCode);

        // The holder gives the screen back; the other account cannot release it.
        var stolenRelease = await bob.PostJsonAsync($"/api/spaces/{spaceId}/bots/{botId}/screen/release", null);
        Assert.Equal(HttpStatusCode.Forbidden, stolenRelease.StatusCode);

        var released = await alice.PostJsonAsync($"/api/spaces/{spaceId}/bots/{botId}/screen/release", null);
        Assert.Equal(HttpStatusCode.OK, released.StatusCode);
        Assert.Contains("/novnc/session/view/", (await released.Content.ReadTokenAsync()).Prop("url").Str(), StringComparison.Ordinal);
        var (_, afterRelease, _) = api.Sandbox.Modes[^1];
        Assert.False(afterRelease);

        // The control path fails closed after the lease is gone.
        var gone = await internalClient.PostJsonAsync("/api/internal/screen-target", new { path = controlPath, query = (string?)null });
        Assert.Equal(HttpStatusCode.Forbidden, gone.StatusCode);
    }

    [Fact]
    public async Task A_shell_needs_the_lease_and_its_path_ends_with_it()
    {
        var (client, spaceId, botId) = await NewBotAsync();
        var terminalUrl = $"/api/spaces/{spaceId}/bots/{botId}/screen/terminal";

        var refused = await client.PostJsonAsync(terminalUrl, null);
        Assert.Equal(HttpStatusCode.Forbidden, refused.StatusCode);

        await client.PostJsonAsync($"/api/spaces/{spaceId}/bots/{botId}/screen/takeover", null);
        var shell = await client.PostJsonAsync(terminalUrl, null);
        Assert.Equal(HttpStatusCode.OK, shell.StatusCode);
        var path = (await shell.Content.ReadTokenAsync()).Prop("url").Str()!.Split('?')[0];
        Assert.Contains("/novnc/session/control/", path, StringComparison.Ordinal);

        // The websockify path of the shell maps to the terminal token of the lease.
        var internalClient = InternalClient();
        var socketPath = path[..path.LastIndexOf('/')] + "/websockify";
        var held = await internalClient.PostJsonAsync("/api/internal/screen-target", new { path = socketPath, query = (string?)null });
        Assert.Equal(HttpStatusCode.OK, held.StatusCode);
        Assert.StartsWith("http://127.0.0.1:6080/websockify?token=terminal-", (await held.Content.ReadTokenAsync()).Prop("url").Str(), StringComparison.Ordinal);

        await client.PostJsonAsync($"/api/spaces/{spaceId}/bots/{botId}/screen/release", null);
        var gone = await internalClient.PostJsonAsync("/api/internal/screen-target", new { path = socketPath, query = (string?)null });
        Assert.Equal(HttpStatusCode.Forbidden, gone.StatusCode);
    }

    [Fact]
    public async Task A_url_request_that_does_not_wake_gives_204_and_starts_no_computer()
    {
        var (client, spaceId, botId) = await NewBotAsync();

        var response = await client.GetAsync($"/api/spaces/{spaceId}/bots/{botId}/screen/url?wake=false");
        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.Empty(api.Sandbox.Modes);

        // The default still starts the computer and gives the URL.
        Assert.Contains("/novnc/session/view/", (await client.GetTokenAsync($"/api/spaces/{spaceId}/bots/{botId}/screen/url")).Prop("url").Str(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_internal_check_refuses_a_control_path_when_the_lease_expired()
    {
        var (alice, spaceId, botId) = await NewBotAsync();
        var control = await alice.PostJsonAsync($"/api/spaces/{spaceId}/bots/{botId}/screen/takeover", null);
        var controlPath = (await control.Content.ReadTokenAsync()).Prop("url").Str()!.Split('?')[0];

        await using (var scope = api.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<Autobots.Data.Persistence.AutobotsDbContext>();
            await db.ScreenControlLeases.ExecuteUpdateAsync(s => s.SetProperty(l => l.ExpiresAt, DateTimeOffset.UtcNow.AddMinutes(-1)));
        }

        var internalClient = InternalClient();
        var refused = await internalClient.PostJsonAsync("/api/internal/screen-target", new { path = controlPath, query = (string?)null });
        Assert.Equal(HttpStatusCode.Forbidden, refused.StatusCode);
    }
}
