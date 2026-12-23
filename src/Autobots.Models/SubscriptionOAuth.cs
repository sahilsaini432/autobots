using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Autobots.Auth;
using Microsoft.AspNetCore.WebUtilities;

namespace Autobots.Models;

public sealed record SubscriptionCredential(string Access, string Refresh, DateTimeOffset ExpiresAt, string? EnterpriseDomain = null);
public sealed record DeviceAuthorization(string DeviceCode, string UserCode, int Interval, int ExpiresIn);
public sealed record DeviceTokenResult(string? AccessToken, string? Error, int? Interval);

public sealed partial class SubscriptionOAuth(IHttpClientFactory factory)
{
    public const string HttpClientName = "model-subscription-oauth";
    public const string Claude = "anthropic-subscription";
    public const string Copilot = "github-copilot";
    public const string ClaudeLabel = "Claude Pro/Max";
    public const string CopilotLabel = "GitHub Copilot";
    private const string ClaudeClient = "9d1c250a-e61b-44d9-88ed-5944d1962f5e";
    private const string GitHubClient = "Iv1.b507a08c87ecfe98";
    private const string Redirect = "https://platform.claude.com/oauth/code/callback";
    private const string TokenUrl = "https://platform.claude.com/v1/oauth/token";
    private const string Scope = "org:create_api_key user:profile user:inference user:sessions:claude_code user:mcp_servers user:file_upload";

    public static string RandomValue() => WebEncoders.Base64UrlEncode(RandomNumberGenerator.GetBytes(32));

    public static string ClaudeAuthorizationUrl(string verifier, string state)
    {
        var challenge = WebEncoders.Base64UrlEncode(SHA256.HashData(Encoding.ASCII.GetBytes(verifier)));
        return QueryHelpers.AddQueryString("https://claude.ai/oauth/authorize", new Dictionary<string, string?>
        {
            ["code"] = "true",
            ["client_id"] = ClaudeClient,
            ["response_type"] = "code",
            ["redirect_uri"] = Redirect,
            ["scope"] = Scope,
            ["code_challenge"] = challenge,
            ["code_challenge_method"] = "S256",
            ["state"] = state,
        });
    }

    public async Task<SubscriptionCredential> ExchangeClaudeAsync(string input, string verifier, string state, CancellationToken ct)
    {
        var value = input.Trim();
        string? code;
        string? suppliedState = null;
        if (Uri.TryCreate(value, UriKind.Absolute, out var uri))
        {
            var query = QueryHelpers.ParseQuery(uri.Query);
            code = query["code"].FirstOrDefault();
            suppliedState = query["state"].FirstOrDefault();
        }
        else if (value.Contains('#', StringComparison.Ordinal))
        {
            var parts = value.Split('#', 2);
            code = parts[0];
            suppliedState = parts[1];
        }
        else if (value.Contains("code=", StringComparison.Ordinal))
        {
            var query = QueryHelpers.ParseQuery(value);
            code = query["code"].FirstOrDefault();
            suppliedState = query["state"].FirstOrDefault();
        }
        else
        {
            code = value;
        }

        if (string.IsNullOrWhiteSpace(code) || (suppliedState is not null && suppliedState != state))
        {
            throw new InvalidRequestException("The authorization code or state is invalid.");
        }

        return await ClaudeTokenAsync(new
        {
            grant_type = "authorization_code",
            client_id = ClaudeClient,
            code,
            state = suppliedState ?? state,
            redirect_uri = Redirect,
            code_verifier = verifier,
        }, ct);
    }

    public Task<SubscriptionCredential> RefreshClaudeAsync(string refresh, CancellationToken ct) =>
        ClaudeTokenAsync(new { grant_type = "refresh_token", client_id = ClaudeClient, refresh_token = refresh }, ct);

    private async Task<SubscriptionCredential> ClaudeTokenAsync(object payload, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, TokenUrl) { Content = JsonContent.Create(payload) };
        using var response = await SendAsync(request, ct);
        using var body = await ReadAsync(response, ct);
        var root = body.RootElement;
        var access = Text(root, "access_token");
        var refresh = Text(root, "refresh_token");
        var seconds = Number(root, "expires_in");
        if (access is null || refresh is null || seconds is null or <= 0 or > 31536000)
        {
            throw Failure();
        }

        return new(access, refresh, DateTimeOffset.UtcNow.AddSeconds(seconds.Value));
    }

    /// <summary>
    /// Reads the company GitHub address as a host in lower case. <c>github.com</c> and an empty
    /// address give null. The server sends requests and tokens to this host, so a free host is not
    /// safe: only one label before <c>.ghe.com</c> passes.
    /// </summary>
    public static string? ParseEnterpriseDomain(string? input)
    {
        if (string.IsNullOrWhiteSpace(input))
        {
            return null;
        }

        var value = input.Trim();
        if (Uri.TryCreate(value, UriKind.Absolute, out var uri))
        {
            value = uri.Host;
        }

        value = value.ToLowerInvariant();
        if (value == "github.com")
        {
            return null;
        }

        if (!EnterpriseHostPattern().IsMatch(value))
        {
            throw new InvalidRequestException("Enter the GitHub address of your company, such as company.ghe.com.");
        }

        return value;
    }

    [GeneratedRegex(@"^[a-z0-9](?:[a-z0-9-]*[a-z0-9])?\.ghe\.com$")]
    private static partial Regex EnterpriseHostPattern();

    public async Task<DeviceAuthorization> StartDeviceAsync(string? enterpriseDomain, CancellationToken ct)
    {
        var domain = enterpriseDomain ?? "github.com";
        using var request = Form($"https://{domain}/login/device/code", new() { ["client_id"] = GitHubClient, ["scope"] = "read:user" });
        using var response = await SendAsync(request, ct);
        using var body = await ReadAsync(response, ct);
        var root = body.RootElement;
        var device = Text(root, "device_code");
        var code = Text(root, "user_code");
        var expires = Number(root, "expires_in");
        var interval = Number(root, "interval") ?? 5;
        if (device is null || code is null || expires is null or <= 0 or > 3600 || interval is <= 0 or > 60)
        {
            throw Failure();
        }

        return new(device, code, interval, expires.Value);
    }

    public async Task<DeviceTokenResult> PollDeviceAsync(string deviceCode, string? enterpriseDomain, CancellationToken ct)
    {
        var domain = enterpriseDomain ?? "github.com";
        using var request = Form($"https://{domain}/login/oauth/access_token", new()
        {
            ["client_id"] = GitHubClient,
            ["device_code"] = deviceCode,
            ["grant_type"] = "urn:ietf:params:oauth:grant-type:device_code",
        });
        using var response = await SendAsync(request, ct);
        using var body = await ReadAsync(response, ct);
        return new(Text(body.RootElement, "access_token"), Text(body.RootElement, "error"), Number(body.RootElement, "interval"));
    }

    public async Task<SubscriptionCredential> RefreshCopilotAsync(string githubToken, string? enterpriseDomain, CancellationToken ct)
    {
        var domain = enterpriseDomain ?? "github.com";
        using var request = new HttpRequestMessage(HttpMethod.Get, $"https://api.{domain}/copilot_internal/v2/token");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", githubToken);
        AddCopilotHeaders(request);
        using var response = await SendAsync(request, ct);
        using var body = await ReadAsync(response, ct);
        var root = body.RootElement;
        var token = Text(root, "token");
        if (token is null || root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("expires_at", out var expires)
            || expires.ValueKind != JsonValueKind.Number || !expires.TryGetInt64(out var unix)
            || unix <= DateTimeOffset.UtcNow.ToUnixTimeSeconds() || unix > DateTimeOffset.UtcNow.AddYears(1).ToUnixTimeSeconds())
        {
            throw Failure();
        }

        return new(token, githubToken, DateTimeOffset.FromUnixTimeSeconds(unix), enterpriseDomain);
    }

    public static void AddCopilotHeaders(HttpRequestMessage request)
    {
        request.Headers.TryAddWithoutValidation("User-Agent", "GitHubCopilotChat/0.35.0");
        request.Headers.TryAddWithoutValidation("Editor-Version", "vscode/1.107.0");
        request.Headers.TryAddWithoutValidation("Editor-Plugin-Version", "copilot-chat/0.35.0");
        request.Headers.TryAddWithoutValidation("Copilot-Integration-Id", "vscode-chat");
    }

    private static HttpRequestMessage Form(string url, Dictionary<string, string> values)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, url) { Content = new FormUrlEncodedContent(values) };
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        request.Headers.TryAddWithoutValidation("User-Agent", "GitHubCopilotChat/0.35.0");
        return request;
    }

    private async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(30));
        var client = factory.CreateClient(HttpClientName);
        client.MaxResponseContentBufferSize = 65536;
        return await client.SendAsync(request, HttpCompletionOption.ResponseContentRead, timeout.Token);
    }

    private static async Task<JsonDocument> ReadAsync(HttpResponseMessage response, CancellationToken ct)
    {
        if (!response.IsSuccessStatusCode || response.Content.Headers.ContentLength > 65536)
        {
            throw Failure();
        }

        await using var stream = await response.Content.ReadAsStreamAsync(ct);
        using var buffer = new MemoryStream();
        var bytes = new byte[4096];
        int read;
        while ((read = await stream.ReadAsync(bytes, ct)) > 0)
        {
            if (buffer.Length + read > 65536)
            {
                throw Failure();
            }

            buffer.Write(bytes, 0, read);
        }

        try { return JsonDocument.Parse(buffer.ToArray()); }
        catch (JsonException) { throw Failure(); }
    }

    private static string? Text(JsonElement root, string name) =>
        root.ValueKind == JsonValueKind.Object && root.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            && !string.IsNullOrWhiteSpace(value.GetString()) ? value.GetString() : null;

    private static int? Number(JsonElement root, string name) =>
        root.ValueKind == JsonValueKind.Object && root.TryGetProperty(name, out var value)
            && value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var number) ? number : null;

    private static InvalidRequestException Failure() => new("The provider could not complete sign-in. Try again.");
}
