using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.WebUtilities;

namespace Autobots.Models.Tests;

public sealed class SubscriptionOAuthTests
{
    private sealed class Handler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> send) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) => send(request, ct);
    }

    private sealed class Factory(HttpMessageHandler handler) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(handler, disposeHandler: false);
    }

    private static HttpResponseMessage Json(string value) =>
        new(HttpStatusCode.OK) { Content = new StringContent(value, Encoding.UTF8, "application/json") };

    [Fact]
    public async Task Claude_uses_pkce_and_rejects_mismatched_state_before_exchange()
    {
        const string verifier = "test-verifier";
        const string state = "test-state";
        var uri = new Uri(SubscriptionOAuth.ClaudeAuthorizationUrl(verifier, state));
        var query = QueryHelpers.ParseQuery(uri.Query);
        Assert.Equal(state, query["state"].ToString());
        Assert.Equal(WebEncoders.Base64UrlEncode(SHA256.HashData(Encoding.ASCII.GetBytes(verifier))), query["code_challenge"].ToString());

        var calls = 0;
        var oauth = new SubscriptionOAuth(new Factory(new Handler(async (request, ct) =>
        {
            calls++;
            Assert.Equal("https://platform.claude.com/v1/oauth/token", request.RequestUri!.ToString());
            using var json = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(ct));
            Assert.Equal(verifier, json.RootElement.GetProperty("code_verifier").GetString());
            Assert.Equal(state, json.RootElement.GetProperty("state").GetString());
            Assert.Equal("auth-code", json.RootElement.GetProperty("code").GetString());
            return Json("""{"access_token":"access","refresh_token":"refresh","expires_in":3600}""");
        })));
        await Assert.ThrowsAsync<Autobots.Auth.InvalidRequestException>(() => oauth.ExchangeClaudeAsync("auth-code#wrong", verifier, state, default));
        Assert.Equal(0, calls);
        var credential = await oauth.ExchangeClaudeAsync("auth-code#test-state", verifier, state, default);
        Assert.Equal("refresh", credential.Refresh);
        Assert.Equal(1, calls);
    }

    [Fact]
    public async Task Copilot_device_flow_and_refresh_use_separate_credentials()
    {
        var calls = 0;
        var oauth = new SubscriptionOAuth(new Factory(new Handler(async (request, ct) =>
        {
            calls++;
            switch (calls)
            {
                case 1:
                    Assert.Equal("github.com", request.RequestUri!.Host);
                    return Json("""{"device_code":"device-secret","user_code":"ABCD-1234","interval":5,"expires_in":900}""");
                case 2:
                    Assert.Contains("device_code=device-secret", await request.Content!.ReadAsStringAsync(ct));
                    return Json("""{"error":"authorization_pending"}""");
                case 3:
                    Assert.Equal("Bearer github-token", request.Headers.Authorization!.ToString());
                    Assert.Equal("api.github.com", request.RequestUri!.Host);
                    return Json($$"""{"token":"copilot-token","expires_at":{{DateTimeOffset.UtcNow.AddHours(1).ToUnixTimeSeconds()}}}""");
                default:
                    throw new InvalidOperationException();
            }
        })));
        var device = await oauth.StartDeviceAsync(null, default);
        Assert.Equal("ABCD-1234", device.UserCode);
        Assert.Equal("authorization_pending", (await oauth.PollDeviceAsync(device.DeviceCode, null, default)).Error);
        var credential = await oauth.RefreshCopilotAsync("github-token", null, default);
        Assert.Equal("copilot-token", credential.Access);
        Assert.Equal("github-token", credential.Refresh);
    }

    [Fact]
    public async Task Copilot_enterprise_sign_in_uses_the_company_address()
    {
        var calls = 0;
        var oauth = new SubscriptionOAuth(new Factory(new Handler(async (request, ct) =>
        {
            calls++;
            switch (calls)
            {
                case 1:
                    Assert.Equal("company.ghe.com", request.RequestUri!.Host);
                    Assert.Equal("/login/device/code", request.RequestUri.AbsolutePath);
                    return Json("""{"device_code":"device-secret","user_code":"ABCD-1234","interval":5,"expires_in":900}""");
                case 2:
                    Assert.Equal("company.ghe.com", request.RequestUri!.Host);
                    Assert.Equal("/login/oauth/access_token", request.RequestUri.AbsolutePath);
                    return Json("""{"error":"authorization_pending"}""");
                case 3:
                    Assert.Equal("api.company.ghe.com", request.RequestUri!.Host);
                    Assert.Equal("/copilot_internal/v2/token", request.RequestUri.AbsolutePath);
                    return Json($$"""{"token":"copilot-token","expires_at":{{DateTimeOffset.UtcNow.AddHours(1).ToUnixTimeSeconds()}}}""");
                default:
                    throw new InvalidOperationException();
            }
        })));
        var device = await oauth.StartDeviceAsync("company.ghe.com", default);
        Assert.Equal("ABCD-1234", device.UserCode);
        Assert.Equal("authorization_pending", (await oauth.PollDeviceAsync(device.DeviceCode, "company.ghe.com", default)).Error);
        var credential = await oauth.RefreshCopilotAsync("github-token", "company.ghe.com", default);
        Assert.Equal("company.ghe.com", credential.EnterpriseDomain);
        Assert.Equal(3, calls);
    }

    [Theory]
    [InlineData("company.ghe.com", "company.ghe.com")]
    [InlineData("  company.ghe.com  ", "company.ghe.com")]
    [InlineData("https://company.ghe.com", "company.ghe.com")]
    [InlineData("https://company.ghe.com/path", "company.ghe.com")]
    [InlineData("my-company.ghe.com", "my-company.ghe.com")]
    [InlineData(null, null)]
    [InlineData("", null)]
    [InlineData("   ", null)]
    [InlineData("github.com", null)]
    [InlineData("https://github.com", null)]
    public void Parse_enterprise_domain_accepts_hosts_and_urls(string? input, string? expected)
    {
        Assert.Equal(expected, SubscriptionOAuth.ParseEnterpriseDomain(input));
    }

    [Theory]
    [InlineData("evil.com")]
    [InlineData("company.ghe.com.evil.com")]
    [InlineData("ghe.com")]
    [InlineData("a.b.ghe.com")]
    [InlineData("127.0.0.1")]
    [InlineData("company.ghe.com@evil.com")]
    [InlineData("https://company.ghe.com@evil.com")]
    public void Parse_enterprise_domain_refuses_other_addresses(string input)
    {
        Assert.Throws<Autobots.Auth.InvalidRequestException>(() => SubscriptionOAuth.ParseEnterpriseDomain(input));
    }

    [Fact]
    public void Stored_credential_without_an_enterprise_domain_still_deserializes()
    {
        var credential = JsonSerializer.Deserialize<SubscriptionCredential>(
            """{"Access":"a","Refresh":"r","ExpiresAt":"2026-01-01T00:00:00Z"}""")!;
        Assert.Null(credential.EnterpriseDomain);
    }

    [Fact]
    public async Task Provider_errors_do_not_echo_secret_response_bodies()
    {
        var oauth = new SubscriptionOAuth(new Factory(new Handler((_, _) => Task.FromResult(
            new HttpResponseMessage(HttpStatusCode.Unauthorized) { Content = new StringContent("sensitive-token") }))));
        var error = await Assert.ThrowsAsync<Autobots.Auth.InvalidRequestException>(() => oauth.RefreshClaudeAsync("secret", default));
        Assert.DoesNotContain("sensitive-token", error.Message);
        Assert.DoesNotContain("secret", error.Message);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Subscription_clients_send_protocol_headers_and_can_call_a_model(bool claude)
    {
        var handler = new Handler(async (request, ct) =>
        {
            Assert.Equal("Bearer test-token", request.Headers.Authorization!.ToString());
            if (claude)
            {
                Assert.Contains("oauth-2025-04-20", request.Headers.GetValues("anthropic-beta").Single());
                var body = await request.Content!.ReadAsStringAsync(ct);
                Assert.Contains("Claude Code", body);
                return Json("""{"id":"msg_1","type":"message","role":"assistant","model":"m","content":[{"type":"text","text":"OK"}],"stop_reason":"end_turn","stop_sequence":null,"usage":{"input_tokens":1,"output_tokens":1}}""");
            }

            Assert.Equal("conversation-edits", request.Headers.GetValues("Openai-Intent").Single());
            if (request.RequestUri!.AbsolutePath == "/models")
            {
                return Json("""{"data":[{"id":"m","supported_endpoints":["/chat/completions"]}]}""");
            }

            Assert.Equal("user", request.Headers.GetValues("X-Initiator").Single());
            Assert.Equal("/chat/completions", request.RequestUri!.AbsolutePath);
            return Json("""{"id":"c1","object":"chat.completion","created":1,"model":"m","choices":[{"index":0,"finish_reason":"stop","message":{"role":"assistant","content":"OK"}}],"usage":{"prompt_tokens":1,"completion_tokens":1,"total_tokens":2}}""");
        });
        var provider = claude ? (IModelProvider)new ClaudeSubscriptionProvider() : new CopilotSubscriptionProvider();
        var tester = new ConnectionTester(new ModelProviders([provider]), new Factory(handler));
        var result = await tester.TestAsync(provider.Info.Id, new("https://api.individual.githubcopilot.com", "test-token"), "m", default);
        Assert.True(result.Ok, result.Message);
    }
}
