using System.Net;
using System.Security.Cryptography;
using System.Text;
using Autobots.Agent;
using Autobots.Data.Persistence;
using Autobots.Messaging;
using Autobots.Messaging.GitHub;
using Autobots.Models;
using Autobots.Serialization;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace Autobots.Api.IntegrationTests;

[Collection(ApiTestGroup.Name)]
public sealed class GitHubMessagingTests(ApiFixture api)
{
    private const string Secret = "fake-webhook-secret";
    private const string Token = "fake-github-token";
    private const string Repository = "example/project";
    private const string Login = "test-bot";

    private sealed class GitHubHttp : HttpMessageHandler
    {
        public List<(Uri Address, JObject Body)> Posted { get; } = [];
        public List<Uri> Requests { get; } = [];
        public bool LinksIssue { get; set; } = true;

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var address = request.RequestUri!;
            Requests.Add(address);
            Assert.Equal(Token, request.Headers.Authorization?.Parameter);
            Assert.Equal("Bearer", request.Headers.Authorization?.Scheme);
            Assert.True(address.Host is "api.github.com" or "github.example.com");
            JObject result;
            if (request.Method == HttpMethod.Get && address.AbsolutePath.EndsWith("/user", StringComparison.Ordinal))
            {
                result = new JObject { ["login"] = Login };
            }
            else if (address.AbsolutePath.EndsWith("/graphql", StringComparison.Ordinal))
            {
                result = JObject.Parse("""
                    {"data":{"repository":{"pullRequest":{"closingIssuesReferences":{"nodes":[]}}}}}
                    """);
                if (LinksIssue)
                {
                    ((JArray)result["data"]!["repository"]!["pullRequest"]!["closingIssuesReferences"]!["nodes"]!).Add(
                        new JObject { ["number"] = 12, ["repository"] = new JObject { ["nameWithOwner"] = Repository } });
                }
            }
            else if (request.Method == HttpMethod.Get && address.AbsolutePath.EndsWith("/pulls/42", StringComparison.Ordinal))
            {
                result = PullRequest();
            }
            else if (request.Method == HttpMethod.Post && address.AbsolutePath.Contains("/repos/", StringComparison.Ordinal))
            {
                Posted.Add((address, JObject.Parse(await request.Content!.ReadAsStringAsync(cancellationToken))));
                result = new JObject { ["id"] = 9999 };
            }
            else
            {
                throw new InvalidOperationException($"Unexpected fake GitHub request: {request.Method} {address}");
            }

            return new HttpResponseMessage(HttpStatusCode.OK) { Content = HttpJson.Content(result) };
        }
    }

    private sealed record Setup(WebApplicationFactory<Program> Factory, HttpClient Client, Guid SpaceId, Guid BotId, GitHubHttp Http) : IDisposable
    {
        public IServiceProvider Services => Factory.Services;
        public string WebhookPath => $"/api/bots/{BotId}/messaging/github/webhook";
        public void Dispose()
        {
            Client.Dispose();
            Factory.Dispose();
        }
    }

    private async Task<Setup> NewSetupAsync(string? apiUrl = null)
    {
        var handler = new GitHubHttp();
        var factory = api.Instance.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
            services.AddHttpClient(GitHubProvider.HttpClientName).ConfigurePrimaryHttpMessageHandler(() => handler)));
        var (_, email, _) = await TestAccounts.SignUpAsync(api);
        var client = factory.CreateClient();
        using var signIn = await client.PostJsonAsync("/api/auth/sign-in", new { email, password = TestAccounts.Password });
        client.DefaultRequestHeaders.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue(
            "Bearer", (await signIn.Content.ReadTokenAsync()).Prop("accessToken").Str());
        var spaceId = Guid.Parse((await client.GetTokenAsync("/api/spaces")).Items().First().Prop("id").Str()!);
        using var bot = await client.PostJsonAsync($"/api/spaces/{spaceId}/bots", new { name = "Issue helper" });
        var botId = Guid.Parse((await bot.Content.ReadTokenAsync()).Prop("id").Str()!);
        var setup = new Setup(factory, client, spaceId, botId, handler);
        using var connect = await client.PutJsonAsync($"/api/spaces/{spaceId}/bots/{botId}/messaging/github",
            new { fields = new { token = Token, webhookSecret = Secret, apiUrl } });
        Assert.Equal(HttpStatusCode.OK, connect.StatusCode);
        Assert.DoesNotContain(Token, await connect.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        api.Model.Use(_ => FakeModel.Tokens("The pull request is ready."));
        return setup;
    }

    private static JObject Issue(bool pullRequest = false) => new()
    {
        ["id"] = pullRequest ? 142 : 112,
        ["number"] = pullRequest ? 42 : 12,
        ["title"] = "Fix an example",
        ["body"] = "Make the example work.",
        ["html_url"] = $"https://github.com/{Repository}/{(pullRequest ? "pull/42" : "issues/12")}",
        ["user"] = User(pullRequest ? Login : "reporter"),
        ["assignees"] = new JArray(User(Login)),
        ["updated_at"] = "2026-12-30T12:00:00Z",
        ["pull_request"] = pullRequest ? new JObject() : null,
    };

    private static JObject PullRequest() => new()
    {
        ["number"] = 42,
        ["user"] = User(Login),
        ["html_url"] = $"https://github.com/{Repository}/pull/42",
    };

    private static JObject User(string login) => new() { ["login"] = login };

    private static JObject Payload(string action) => new()
    {
        ["action"] = action,
        ["repository"] = new JObject { ["full_name"] = Repository },
        ["sender"] = User("reviewer"),
    };

    private static JObject Assignment()
    {
        var payload = Payload("assigned");
        payload["issue"] = Issue();
        payload["assignee"] = User(Login);
        return payload;
    }

    private static JObject Comment(int id, bool pullRequest = false, string author = "reviewer")
    {
        var payload = Payload("created");
        payload["issue"] = Issue(pullRequest);
        payload["comment"] = new JObject
        {
            ["id"] = id,
            ["body"] = "Please fix this too.",
            ["user"] = User(author),
            ["html_url"] = $"https://github.com/{Repository}/issues/12#issuecomment-{id}",
        };
        return payload;
    }

    private static async Task<HttpResponseMessage> DeliverAsync(Setup s, string eventName, JObject payload, string secret = Secret)
    {
        var bytes = Encoding.UTF8.GetBytes(payload.ToString(Formatting.None));
        using var request = new HttpRequestMessage(HttpMethod.Post, s.WebhookPath) { Content = new ByteArrayContent(bytes) };
        // A webhook never needs a signed-in app account.
        request.Headers.Authorization = null;
        request.Headers.Add("X-GitHub-Event", eventName);
        request.Headers.Add("X-Hub-Signature-256", $"sha256={Convert.ToHexStringLower(HMACSHA256.HashData(Encoding.UTF8.GetBytes(secret), bytes))}");
        using var anonymous = s.Factory.CreateClient();
        return await anonymous.SendAsync(request);
    }

    private static async Task DeliverRepliesAsync(Setup s)
    {
        await s.Services.GetRequiredService<RunHost>().WhenIdleAsync();
        await using var scope = s.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AutobotsDbContext>();
        var connection = await db.MessagingConnections.SingleAsync(c => c.BotId == s.BotId);
        var credential = s.Services.GetRequiredService<SecretProtector>().Unprotect(connection.EncryptedCredential);
        await using var session = await s.Services.GetRequiredService<MessagingProviders>().Get("github")
            .OpenAsync(credential, _ => Task.CompletedTask, CancellationToken.None);
        await s.Services.GetRequiredService<MessagingRelay>().DeliverAsync(connection.Id, session, CancellationToken.None);
    }

    [Fact]
    public async Task Assignment_starts_a_run_and_replies_on_the_issue_without_repeating_a_delivery()
    {
        using var s = await NewSetupAsync();
        using var received = await DeliverAsync(s, "issues", Assignment());
        Assert.Equal(HttpStatusCode.OK, received.StatusCode);
        await DeliverRepliesAsync(s);
        using var repeated = await DeliverAsync(s, "issues", Assignment());
        await DeliverRepliesAsync(s);

        var sent = Assert.Single(s.Http.Posted);
        Assert.Equal($"/repos/{Repository}/issues/12/comments", sent.Address.AbsolutePath);
        Assert.Equal("The pull request is ready.", (string?)sent.Body["body"]);
        await using var scope = s.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AutobotsDbContext>();
        var conversation = await db.MessagingConversations.SingleAsync(c => db.MessagingConnections.Any(connection => connection.Id == c.ConnectionId && connection.BotId == s.BotId));
        Assert.Equal($"{Repository}#12", conversation.ExternalId);
        var run = await db.Runs.SingleAsync(r => r.ThreadId == conversation.ThreadId);
        Assert.Equal(RunStatus.Completed, run.Status);
        Assert.False(await db.RunJobs.AnyAsync(j => j.RunId == run.Id));
    }

    [Fact]
    public async Task Untrusted_signatures_self_comments_and_unassigned_issues_start_no_work()
    {
        using var s = await NewSetupAsync();
        using var bad = await DeliverAsync(s, "issues", Assignment(), "wrong-secret");
        Assert.Equal(HttpStatusCode.Unauthorized, bad.StatusCode);
        using var ownComment = await DeliverAsync(s, "issue_comment", Comment(100, author: Login));
        var unassigned = Comment(101);
        unassigned["issue"]!["assignees"] = new JArray();
        using var ignored = await DeliverAsync(s, "issue_comment", unassigned);
        using var ping = await DeliverAsync(s, "ping", new JObject());
        Assert.Equal(HttpStatusCode.OK, ping.StatusCode);
        await using var scope = s.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AutobotsDbContext>();
        Assert.False(await db.Runs.AnyAsync(r => r.BotId == s.BotId));
    }

    [Fact]
    public async Task PR_and_inline_review_comments_continue_the_issue_but_reply_in_their_own_places()
    {
        using var s = await NewSetupAsync();
        using var assigned = await DeliverAsync(s, "issues", Assignment());
        await DeliverRepliesAsync(s);
        using var comment = await DeliverAsync(s, "issue_comment", Comment(100, pullRequest: true));
        await DeliverRepliesAsync(s);
        var inline = Payload("created");
        inline["pull_request"] = PullRequest();
        inline["comment"] = new JObject
        {
            ["id"] = 200,
            ["in_reply_to_id"] = 199,
            ["user"] = User("outside-contributor"),
            ["body"] = "Please cover this edge case.",
            ["path"] = "Example.cs",
            ["line"] = 5,
            ["diff_hunk"] = "@@ example @@",
        };
        using var reviewComment = await DeliverAsync(s, "pull_request_review_comment", inline);
        await DeliverRepliesAsync(s);
        using var duplicate = await DeliverAsync(s, "pull_request_review_comment", inline);
        await DeliverRepliesAsync(s);
        var review = Payload("submitted");
        review["pull_request"] = PullRequest();
        review["review"] = new JObject { ["id"] = 300, ["user"] = User("outside-contributor"), ["state"] = "changes_requested", ["body"] = "Add a test." };
        using var submitted = await DeliverAsync(s, "pull_request_review", review);
        await DeliverRepliesAsync(s);

        Assert.Equal([
            $"/repos/{Repository}/issues/12/comments",
            $"/repos/{Repository}/issues/42/comments",
            $"/repos/{Repository}/pulls/42/comments/199/replies",
            $"/repos/{Repository}/issues/42/comments",
        ], s.Http.Posted.Select(p => p.Address.AbsolutePath));
        await using var scope = s.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AutobotsDbContext>();
        Assert.Equal(1, await db.Threads.CountAsync(t => t.BotId == s.BotId));
        Assert.Equal(4, await db.Runs.CountAsync(r => r.BotId == s.BotId));
    }

    [Fact]
    public async Task Enterprise_uses_its_own_API_and_graphql_address()
    {
        using var s = await NewSetupAsync("https://github.example.com/api/v3");
        using var comment = await DeliverAsync(s, "issue_comment", Comment(100, pullRequest: true));
        await DeliverRepliesAsync(s);

        Assert.Contains(s.Http.Requests, u => u.AbsoluteUri == "https://github.example.com/api/graphql");
        Assert.Equal($"https://github.example.com/api/v3/repos/{Repository}/issues/42/comments", Assert.Single(s.Http.Posted).Address.AbsoluteUri);
    }

    [Fact]
    public async Task A_new_comment_does_not_redirect_a_reply_already_in_progress()
    {
        using var s = await NewSetupAsync();
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        async IAsyncEnumerable<string> Replies(FakeCall call)
        {
            if (call.Index == 0)
            {
                started.TrySetResult();
                await release.Task.WaitAsync(call.Cancellation);
            }

            yield return call.Index == 0 ? "Issue reply." : "Review reply.";
        }

        api.Model.Use(Replies);
        using var assigned = await DeliverAsync(s, "issues", Assignment());
        await started.Task.WaitAsync(TimeSpan.FromSeconds(30));
        try
        {
            using var comment = await DeliverAsync(s, "issue_comment", Comment(100, pullRequest: true));
            Assert.Equal(HttpStatusCode.OK, comment.StatusCode);
        }
        finally
        {
            release.TrySetResult();
        }

        await DeliverRepliesAsync(s);

        Assert.Equal([
            ($"/repos/{Repository}/issues/12/comments", "Issue reply."),
            ($"/repos/{Repository}/issues/42/comments", "Review reply."),
        ], s.Http.Posted.Select(p => (p.Address.AbsolutePath, (string?)p.Body["body"])));
        await using var scope = s.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AutobotsDbContext>();
        Assert.Equal(1, await db.Runs.CountAsync(r => r.BotId == s.BotId));
    }

    [Fact]
    public async Task Missing_or_malformed_signatures_and_oversized_bodies_are_refused()
    {
        using var s = await NewSetupAsync();
        using var anonymous = s.Factory.CreateClient();
        using var unsigned = await anonymous.PostAsync(s.WebhookPath, HttpJson.Content(Assignment()));
        Assert.Equal(HttpStatusCode.Unauthorized, unsigned.StatusCode);
        using var malformedRequest = new HttpRequestMessage(HttpMethod.Post, s.WebhookPath) { Content = HttpJson.Content(Assignment()) };
        malformedRequest.Headers.Add("X-Hub-Signature-256", $"sha256={new string('z', 64)}");
        using var malformed = await anonymous.SendAsync(malformedRequest);
        Assert.Equal(HttpStatusCode.Unauthorized, malformed.StatusCode);
        using var oversized = await anonymous.PostAsync(s.WebhookPath, new ByteArrayContent(new byte[GitHubWebhook.MaxBodyBytes + 1]));
        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, oversized.StatusCode);
    }

    [Fact]
    public async Task An_unlinked_PR_gets_its_own_conversation_and_a_foreign_reply_origin_is_refused()
    {
        using var s = await NewSetupAsync();
        s.Http.LinksIssue = false;
        using var comment = await DeliverAsync(s, "issue_comment", Comment(100, pullRequest: true));
        await DeliverRepliesAsync(s);
        await using var scope = s.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AutobotsDbContext>();
        var connection = await db.MessagingConnections.SingleAsync(c => c.BotId == s.BotId);
        Assert.Equal($"{Repository}#42", (await db.MessagingConversations.SingleAsync(c => c.ConnectionId == connection.Id)).ExternalId);
        var credential = s.Services.GetRequiredService<SecretProtector>().Unprotect(connection.EncryptedCredential);
        await using var session = await s.Services.GetRequiredService<MessagingProviders>().Get("github")
            .OpenAsync(credential, _ => Task.CompletedTask, CancellationToken.None);
        await Assert.ThrowsAsync<Autobots.Auth.InvalidRequestException>(() =>
            session.SendAsync($"{Repository}#42", "https://other.example.com/comments", "No credential leaks.", CancellationToken.None));
        Assert.Single(s.Http.Posted);
    }
}
