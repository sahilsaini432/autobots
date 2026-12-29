using System.Text;
using Autobots.Data.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Autobots.Agent;

public sealed partial class RunExecutor
{
    private const int MaxTitleLength = 60;
    private const int MaxTitleSource = 1000;
    private static readonly TimeSpan TitleTimeout = TimeSpan.FromSeconds(30);

    /// <summary>
    /// Gives a chat without a name a short one, from its first message and reply. A name that the person set stays.
    /// A failure does not change the run, and the next reply in the chat tries again.
    /// </summary>
    private async Task TitleAsync(Attempt a, IChatClient client)
    {
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(a.Handover);
            timeout.CancelAfter(TitleTimeout);
            await using var scope = scopes.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<AutobotsDbContext>();
            var thread = db.Threads.Where(t => t.Id == a.ThreadId && t.Title == null);
            if (!await thread.AnyAsync(timeout.Token))
            {
                return;
            }

            var messages = db.Messages.Where(m => m.ThreadId == a.ThreadId).OrderBy(m => m.Seq);
            var firstUser = await messages.FirstOrDefaultAsync(m => m.Role == "user", timeout.Token);
            var first = firstUser ?? await messages.FirstOrDefaultAsync(timeout.Token);
            if (first is null)
            {
                return;
            }

            var reply = await messages.FirstOrDefaultAsync(m => m.Role == "bot" && m.Id != first.Id, timeout.Token);

            ChatMessage[] request =
            [
                new(ChatRole.System, ChatTitlePrompts.System),
                new(ChatRole.User, ChatTitlePrompts.Exchange(Cut(ModelText(first)), Cut(reply is null ? "" : ModelText(reply)))),
            ];
            var answer = new StringBuilder();
            await foreach (var update in client.GetStreamingResponseAsync(request, null, timeout.Token))
            {
                answer.Append(update.Text);
            }

            var title = answer.ToString().Trim().Split('\n')[0].Trim().Trim('"', '\'', '*', '#', '.', ' ');
            title = string.Join(" ", title.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Take(3));
            if (title.Length == 0)
            {
                return;
            }

            if (title.Length > MaxTitleLength)
            {
                title = title[..MaxTitleLength].TrimEnd();
            }

            // The filter runs again in the update, so a rename during the model call wins.
            if (await thread.ExecuteUpdateAsync(s => s.SetProperty(t => t.Title, title), timeout.Token) == 0)
            {
                return;
            }

            var signals = new PostgresSignalPublisher(db);
            await signals.PublishAsync(ChatTopics.Thread(a.ThreadId), CancellationToken.None);
            await signals.PublishAsync(ChatTopics.Threads(a.SpaceId, a.AccountId), CancellationToken.None);
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            LogTitleFailed(logger, a.RunId, e);
        }

        static string Cut(string text) => text.Length <= MaxTitleSource ? text : text[..MaxTitleSource];
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "The chat of run {RunId} did not get a name.")]
    private static partial void LogTitleFailed(ILogger logger, Guid runId, Exception e);
}
