using System.Net.Http.Headers;
using System.Text;
using Autobots.Auth;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace Autobots.Messaging.GitHub;

internal sealed record GitHubCredential(string Token, string WebhookSecret, Uri ApiUrl)
{
    public static GitHubCredential Parse(string credential)
    {
        var fields = JObject.Parse(credential);
        var token = (string?)fields["token"];
        var secret = (string?)fields["webhookSecret"];
        var address = (string?)fields["apiUrl"];
        if (string.IsNullOrWhiteSpace(token) || string.IsNullOrWhiteSpace(secret))
        {
            throw new InvalidRequestException("Enter the GitHub token and webhook secret.");
        }

        if (!Uri.TryCreate(string.IsNullOrWhiteSpace(address) ? "https://api.github.com/" : address.TrimEnd('/') + "/", UriKind.Absolute, out var api)
            || api.Scheme != Uri.UriSchemeHttps || api.UserInfo.Length > 0 || api.Query.Length > 0 || api.Fragment.Length > 0
            || api.AbsolutePath is not ("/" or "/api/v3/"))
        {
            throw new InvalidRequestException("Enter an HTTPS Enterprise API URL, for example https://github.example.com/api/v3.");
        }

        return new(token, secret, api);
    }
}

internal sealed class GitHubClient(HttpClient http, GitHubCredential credential)
{
    public Uri Address(string path) => new(credential.ApiUrl, path);

    public async Task<JObject> GetAsync(string path, CancellationToken ct) =>
        await SendAsync(HttpMethod.Get, Address(path), null, ct);

    public async Task<JObject> PostAsync(Uri address, JObject body, CancellationToken ct) =>
        await SendAsync(HttpMethod.Post, address, body, ct);

    public async Task<(string Repository, int Number)?> LinkedIssueAsync(string owner, string repository, int number, CancellationToken ct)
    {
        var graphql = credential.ApiUrl.AbsolutePath == "/api/v3/"
            ? new Uri(credential.ApiUrl, "/api/graphql") : Address("graphql");
        var result = await PostAsync(graphql, new JObject
        {
            ["query"] = """
                query($owner: String!, $repo: String!, $number: Int!) {
                  repository(owner: $owner, name: $repo) {
                    pullRequest(number: $number) {
                      closingIssuesReferences(first: 1) {
                        nodes { number repository { nameWithOwner } }
                      }
                    }
                  }
                }
                """,
            ["variables"] = new JObject { ["owner"] = owner, ["repo"] = repository, ["number"] = number },
        }, ct);
        if (result["errors"] is JArray { Count: > 0 })
        {
            throw new ServiceUnavailableException("GitHub could not resolve the issue linked to this pull request.");
        }

        var issue = result["data"]?["repository"]?["pullRequest"]?["closingIssuesReferences"]?["nodes"]?.FirstOrDefault();
        return issue?["repository"]?["nameWithOwner"]?.Value<string>() is { } name && issue["number"]?.Value<int>() is > 0
            ? (name, issue["number"]!.Value<int>()) : null;
    }

    private async Task<JObject> SendAsync(HttpMethod method, Uri address, JObject? body, CancellationToken ct)
    {
        // Enterprise can be on a private network, but neither a webhook nor a response may change the credential's origin.
        if (address.GetLeftPart(UriPartial.Authority) != credential.ApiUrl.GetLeftPart(UriPartial.Authority))
        {
            throw new InvalidRequestException("The GitHub reply address does not belong to this connection.");
        }

        using var request = new HttpRequestMessage(method, address);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", credential.Token);
        request.Headers.Accept.ParseAdd("application/vnd.github+json");
        request.Headers.UserAgent.ParseAdd("Autobots/1.0");
        if (body is not null)
        {
            request.Content = new StringContent(body.ToString(Formatting.None), Encoding.UTF8, "application/json");
        }

        using var response = await http.SendAsync(request, ct);
        if (response.StatusCode is System.Net.HttpStatusCode.Unauthorized or System.Net.HttpStatusCode.Forbidden)
        {
            throw new InvalidRequestException("GitHub did not accept the token or its repository permissions.");
        }

        if (!response.IsSuccessStatusCode)
        {
            throw new ServiceUnavailableException("GitHub could not complete this request.");
        }

        return JObject.Parse(await response.Content.ReadAsStringAsync(ct));
    }
}
