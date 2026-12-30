using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Autobots.Auth;
using Autobots.Data.Persistence;
using Autobots.Models;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace Autobots.Messaging.GitHub;

public sealed partial class GitHubWebhook(AutobotsDbContext db, SecretProtector protector, IHttpClientFactory http, MessagingRelay relay)
{
    public const int MaxBodyBytes = 1024 * 1024;

    public async Task<IResult> ReceiveAsync(Guid botId, HttpRequest request, CancellationToken ct)
    {
        var connection = await db.MessagingConnections.AsNoTracking()
            .FirstOrDefaultAsync(c => c.BotId == botId && c.Provider == MessagingCatalog.GitHub, ct);
        if (connection is null || !await db.Bots.AnyAsync(b => b.Id == botId && b.ArchivedAt == null, ct))
        {
            return Results.Unauthorized();
        }

        if (request.ContentLength > MaxBodyBytes)
        {
            return Results.StatusCode(StatusCodes.Status413PayloadTooLarge);
        }

        using var body = new MemoryStream();
        var buffer = new byte[8192];
        int read;
        while ((read = await request.Body.ReadAsync(buffer, ct)) > 0)
        {
            if (body.Length + read > MaxBodyBytes)
            {
                return Results.StatusCode(StatusCodes.Status413PayloadTooLarge);
            }

            body.Write(buffer, 0, read);
        }

        var credential = GitHubCredential.Parse(protector.Unprotect(connection.EncryptedCredential));
        var bytes = body.ToArray();
        if (!VerifySignature(bytes, credential.WebhookSecret, request.Headers["X-Hub-Signature-256"].ToString()))
        {
            return Results.Unauthorized();
        }

        var eventName = request.Headers["X-GitHub-Event"].ToString();
        if (eventName == "ping")
        {
            return Results.Ok();
        }

        try
        {
            using var client = http.CreateClient(GitHubProvider.HttpClientName);
            var message = await ParseAsync(eventName, JObject.Parse(Encoding.UTF8.GetString(bytes)), connection.ExternalName, new GitHubClient(client, credential), ct);
            if (message is not null)
            {
                await relay.ReceiveAsync(connection.Id, message, ct);
            }
        }
        catch (JsonException)
        {
            return Results.BadRequest();
        }
        catch (ClientException e)
        {
            return Results.StatusCode(e.StatusCode);
        }

        return Results.Ok();
    }

    private static bool VerifySignature(byte[] body, string secret, string signature)
    {
        if (!signature.StartsWith("sha256=", StringComparison.Ordinal) || signature.Length != 71)
        {
            return false;
        }

        try
        {
            return CryptographicOperations.FixedTimeEquals(Convert.FromHexString(signature[7..]),
                HMACSHA256.HashData(Encoding.UTF8.GetBytes(secret), body));
        }
        catch (FormatException)
        {
            return false;
        }
    }

    internal static string ConversationPath(string conversationId)
    {
        var parts = conversationId.Split('#');
        if (parts.Length != 2 || !RepositoryPattern().IsMatch(parts[0]) || !int.TryParse(parts[1], out var number) || number <= 0)
        {
            throw new InvalidRequestException("This GitHub conversation does not identify an issue.");
        }

        return $"repos/{parts[0]}/issues/{number.ToString(CultureInfo.InvariantCulture)}";
    }

    private static bool IsBot(JToken? user, string login) =>
        string.Equals((string?)user?["login"], login, StringComparison.OrdinalIgnoreCase);

    private static async Task<InboundMessage?> ParseAsync(string eventName, JObject payload, string login, GitHubClient github, CancellationToken ct)
    {
        var action = (string?)payload["action"];
        var issue = payload["issue"];
        var pr = payload["pull_request"];
        var comment = payload["comment"];
        var review = payload["review"];
        var repository = (string?)payload["repository"]?["full_name"];
        if (repository is null || !RepositoryPattern().IsMatch(repository))
        {
            return null;
        }

        var assignment = eventName == "issues" && action == "assigned" && IsBot(payload["assignee"], login);
        JToken? source;
        if (assignment)
        {
            source = issue;
        }
        else if (eventName == "issue_comment" && action == "created")
        {
            var isPr = issue?["pull_request"] is JObject;
            if (isPr)
            {
                if (!IsBot(issue?["user"], login))
                {
                    return null;
                }

                pr = await github.GetAsync($"repos/{repository}/pulls/{issue!["number"]!.Value<int>()}", ct);
            }
            else if (!(issue?["assignees"]?.Any(user => IsBot(user, login)) ?? false))
            {
                return null;
            }

            source = comment;
        }
        else if ((eventName == "pull_request_review" && action == "submitted")
                 || (eventName == "pull_request_review_comment" && action == "created"))
        {
            source = eventName == "pull_request_review" ? review : comment;
        }
        else
        {
            return null;
        }

        if (source is null || (!assignment && IsBot(source["user"], login)) || (pr is not null && !IsBot(pr["user"], login)))
        {
            return null;
        }

        var number = (pr ?? issue)?["number"]?.Value<int>() ?? 0;
        var id = source["id"]?.ToString();
        if (number <= 0 || string.IsNullOrEmpty(id))
        {
            return null;
        }

        var conversation = $"{repository}#{number}";
        var replyAddress = github.Address($"repos/{repository}/issues/{number}/comments");
        if (pr is not null)
        {
            var repoParts = repository.Split('/');
            if (await github.LinkedIssueAsync(repoParts[0], repoParts[1], number, ct) is { } linked
                && RepositoryPattern().IsMatch(linked.Repository))
            {
                conversation = $"{linked.Repository}#{linked.Number}";
            }

            if (eventName == "pull_request_review_comment")
            {
                var root = comment?["in_reply_to_id"] ?? comment?["id"];
                replyAddress = github.Address($"repos/{repository}/pulls/{number}/comments/{root}/replies");
            }
        }

        var author = (string?)(assignment ? payload["sender"] : source["user"])?["login"] ?? "GitHub";
        var detail = assignment
            ? $"Issue: {issue?["title"]}\n{issue?["body"]}"
            : $"Comment or review: {source["body"]}";
        if (review is not null)
        {
            detail += $"\nReview state: {review["state"]}";
        }

        if (eventName == "pull_request_review_comment")
        {
            detail += $"\nFile: {comment?["path"]}, line: {comment?["line"] ?? comment?["original_line"]}\nDiff:\n{comment?["diff_hunk"]}";
        }

        var text = $"{(assignment ? GitHubPrompts.Assignment : GitHubPrompts.FollowUp)}{GitHubPrompts.Reply}\n" +
                   $"Issue conversation: {conversation}\nSource: {source["html_url"] ?? (pr ?? issue)?["html_url"]}\n{detail}";
        var nonce = assignment ? $"assignment:{id}:{issue?["updated_at"]}" : $"{eventName}:{id}";
        return new InboundMessage(nonce, conversation, author, text, false, [], replyAddress.AbsoluteUri);
    }

    [GeneratedRegex(@"^[A-Za-z0-9_][A-Za-z0-9_.-]*/[A-Za-z0-9_][A-Za-z0-9_.-]*$", RegexOptions.CultureInvariant)]
    private static partial Regex RepositoryPattern();
}
