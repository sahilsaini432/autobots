using Newtonsoft.Json.Linq;

namespace Autobots.Messaging.GitHub;

public sealed class GitHubProvider(IHttpClientFactory http) : IMessagingProvider
{
    public const string HttpClientName = "github-messaging";
    public string Id => MessagingCatalog.GitHub;

    public async Task<string> VerifyAsync(string credential, CancellationToken cancellationToken)
    {
        using var client = http.CreateClient(HttpClientName);
        var github = new GitHubClient(client, GitHubCredential.Parse(credential));
        var user = await github.GetAsync("user", cancellationToken);
        return (string?)user["login"] ?? throw new Autobots.Auth.InvalidRequestException("GitHub did not return an account name.");
    }

    public Task<IMessagingSession> OpenAsync(string credential, Func<InboundMessage, Task> onMessage, CancellationToken cancellationToken) =>
        Task.FromResult<IMessagingSession>(new Session(http.CreateClient(HttpClientName), GitHubCredential.Parse(credential)));

    private sealed class Session(HttpClient http, GitHubCredential credential) : IMessagingSession
    {
        public async Task SendAsync(string conversationId, string? replyAddress, string text, CancellationToken cancellationToken)
        {
            var github = new GitHubClient(http, credential);
            var path = GitHubWebhook.ConversationPath(conversationId);
            var address = replyAddress is null ? github.Address($"{path}/comments") : new Uri(replyAddress);
            foreach (var chunk in TextChunks.Split(text, 60000))
            {
                await github.PostAsync(address, new JObject { ["body"] = chunk }, cancellationToken);
            }
        }

        public ValueTask DisposeAsync()
        {
            http.Dispose();
            return ValueTask.CompletedTask;
        }
    }
}
