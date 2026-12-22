using System.Text;
using System.Text.Json;
using Autobots.Agent.Tools;
using Autobots.Data.Entities;
using Autobots.Data.Persistence;
using Autobots.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Newtonsoft.Json.Linq;

namespace Autobots.Agent;

/// <summary>Tool calls of a run: how a call is stored, asked about, run and read back by the model.</summary>
/// <remarks>
/// A tool call is one <c>tool_call</c> block in the message of the bot. The block holds the whole state of the call:
/// <c>pending</c> (the model asked), <c>awaiting</c> (an approval is open), then <c>done</c>, <c>denied</c> or <c>error</c>.
/// The state is in the database, so a process that takes over the run continues where the last one stopped.
/// </remarks>
public sealed partial class RunExecutor
{
    public const string CallPending = "pending";
    public const string CallAwaiting = "awaiting";
    public const string CallDone = "done";
    public const string CallDenied = "denied";
    public const string CallError = "error";

    public const string DeniedResult = "The person did not allow this tool call. The tool did not run. Tell the person that you did not do it.";

    private const int MaxResultChars = 20000;

    private enum CallsState
    {
        Done,
        Parked,
    }

    private async Task<ChatOptions?> ToolOptionsAsync(Attempt a)
    {
        if (!a.ComputerUseOpened)
        {
            a.ComputerUseOpened = true;
            a.ComputerUse = await OpenComputerUseAsync(a);
        }

        await LoadToolsAsync(a);
        return BuildToolOptions(a);
    }

    private async Task LoadToolsAsync(Attempt a)
    {
        await using var scope = scopes.CreateAsyncScope();
        // The registry is a singleton. The tools of the integrations depend on the bot, so they are read for each attempt.
        var db = scope.ServiceProvider.GetRequiredService<AutobotsDbContext>();
        var usesComputer = await db.Bots.Where(b => b.Id == a.BotId).Select(b => b.UsesComputer).FirstOrDefaultAsync(a.Token);
        a.Tools = await scope.ServiceProvider.GetRequiredService<ToolRegistry>().ForBotAsync(a.BotId, usesComputer, true, a.Token);
        a.ComputerModeTools = [.. a.Tools.OfType<ScreenTool>(), new LeaveComputerModeTool()];

        var enter = a.Tools.OfType<EnterComputerModeTool>().FirstOrDefault();
        if (enter is not null && a.ComputerUse is not null)
        {
            // A screen specialist does the screen work: the main model enters computer mode instead of driving the screen itself.
            a.Tools = [.. a.Tools.Where(t => t is not ScreenTool and not EnterComputerModeTool), enter];
        }
        else if (enter is not null)
        {
            // Without a screen specialist the main model drives the screen with the screen tools.
            a.Tools = [.. a.Tools.Where(t => t is not EnterComputerModeTool)];
        }
    }

    private static ChatOptions? BuildToolOptions(Attempt a) =>
        a.Tools.Count == 0 ? null : new ChatOptions
        {
            Tools = [.. a.Tools.Select(t => AIFunctionFactory.CreateDeclaration(
                t.Definition.Name, t.Definition.Description, JsonElement.Parse(t.Definition.ParametersSchema)))],
        };

    /// <summary>
    /// Resolves the computer-use model of this run. Returns null when the role has no model, when the
    /// model is the main model, or when the pinned connection is gone: then the main model drives the screen itself.
    /// </summary>
    private async Task<ModelClient?> OpenComputerUseAsync(Attempt a)
    {
        var pin = PinOf(a.Checkpoint, ModelRoles.ComputerUse);
        ModelClient? made;
        try
        {
            made = await clients.CreateAsync(a.SpaceId, a.AccountId, a.BotId, ModelRoles.ComputerUse, pin, a.Token);
        }
        catch (PermanentRunException)
        {
            return null;
        }

        if (made is null)
        {
            return null;
        }

        if (pin is null)
        {
            await SavePinAsync(a, ModelRoles.ComputerUse, made.Pin);
        }

        if (PinOf(a.Checkpoint, ModelRoles.Main) is { } mainPin && made.Pin == mainPin)
        {
            made.Dispose();
            return null;
        }

        return made;
    }

    // ----- models -----

    private async Task<ModelClient> OpenMainAsync(Attempt a)
    {
        var pin = PinOf(a.Checkpoint, ModelRoles.Main);
        var made = await clients.CreateAsync(a.SpaceId, a.AccountId, a.BotId, ModelRoles.Main, pin, a.Token)
            ?? throw new PermanentRunException("No model is set for the main role. Choose one in the model settings.");
        if (pin is null)
        {
            await SavePinAsync(a, ModelRoles.Main, made.Pin);
        }

        return made;
    }

    private static ModelPin? PinOf(JObject checkpoint, string role) =>
        checkpoint[role] is JObject pin && Guid.TryParse((string?)pin["connectionId"], out var id) && (string?)pin["modelId"] is { } model
            ? new ModelPin(id, model)
            : null;

    /// <summary>Writes the pin into the checkpoint of the run. A later attempt uses the same model, also after a wait.</summary>
    private async Task SavePinAsync(Attempt a, string role, ModelPin pin)
    {
        a.Checkpoint[role] = new JObject { ["connectionId"] = pin.ConnectionId.ToString("D"), ["modelId"] = pin.ModelId };
        await GuardAsync(a, async db =>
        {
            var run = await db.Runs.FirstAsync(r => r.Id == a.RunId);
            run.Checkpoint = (JObject)a.Checkpoint.DeepClone();
            if (role == ModelRoles.Main)
            {
                run.ModelId = pin.ModelId;
            }

            await db.SaveChangesAsync();
        });
    }

    // ----- model view of the thread -----

    /// <summary>
    /// The messages that the model reads for one stored message. A bot message with tool calls becomes an assistant message
    /// with the calls, followed by a tool message with the results. A call without a result is left out.
    /// </summary>
    private static IEnumerable<ChatMessage> ModelMessages(Message message)
    {
        var contents = new List<AIContent>();
        var results = new List<AIContent>();
        var text = ModelText(message);
        if (text.Length > 0)
        {
            contents.Add(new TextContent(text));
        }

        foreach (var block in message.Blocks.OfType<JObject>().Where(b => (string?)b["type"] == "tool_call"))
        {
            if ((string?)block["status"] is not (CallDone or CallDenied or CallError))
            {
                continue;
            }

            var id = (string)block["callId"]!;
            var arguments = JsonSerializer.Deserialize<Dictionary<string, object?>>(block["arguments"]?.ToString() ?? "{}");
            contents.Add(new FunctionCallContent(id, (string)block["name"]!, arguments));
            var result = (string?)block["result"] ?? "";
            if (block["images"] is JArray { Count: > 0 } images)
            {
                // A tool result can carry images, like a screenshot. The model reads them beside the text.
                List<AIContent> resultContents = [new TextContent(result)];
                foreach (var image in images.OfType<JValue>().Select(v => (string?)v))
                {
                    if (!string.IsNullOrEmpty(image))
                    {
                        resultContents.Add(new DataContent(Convert.FromBase64String(image), "image/png"));
                    }
                }

                results.Add(new FunctionResultContent(id, resultContents));
            }
            else
            {
                results.Add(new FunctionResultContent(id, result));
            }
        }

        if (contents.Count > 0)
        {
            yield return new ChatMessage(message.Role switch { "bot" => ChatRole.Assistant, "system" => ChatRole.System, _ => ChatRole.User }, contents);
        }

        if (results.Count > 0)
        {
            yield return new ChatMessage(ChatRole.Tool, results);
        }
    }

    private static JObject CallBlock(FunctionCallContent call)
    {
        var arguments = call.Arguments is null ? new JObject() : JObject.Parse(JsonSerializer.Serialize(call.Arguments));
        return new JObject
        {
            ["type"] = "tool_call",
            ["callId"] = string.IsNullOrEmpty(call.CallId) ? Guid.NewGuid().ToString("N") : call.CallId,
            ["name"] = call.Name,
            ["arguments"] = arguments,
            ["status"] = CallPending,
        };
    }

    // ----- resolve -----

    /// <summary>
    /// Takes the open calls of the newest bot message of this run, one by one, until all have a result.
    /// A call that needs a person parks the run. The run resumes here after the person decides.
    /// </summary>
    private async Task<CallsState> ResolveCallsAsync(Attempt a)
    {
        while (true)
        {
            a.Token.ThrowIfCancellationRequested();
            var (messageId, call) = await NextCallAsync(a);
            if (call is null)
            {
                return CallsState.Done;
            }

            var callId = (string)call["callId"]!;
            var name = (string)call["name"]!;
            var arguments = (JObject)call["arguments"]!;
            if (a.Tools.FirstOrDefault(t => t.Definition.Name == name) is not { } tool)
            {
                await SetCallAsync(a, messageId, callId, c => Finish(c, CallError, "This tool is not available."));
                continue;
            }

            if ((string?)call["status"] == CallPending)
            {
                if (await AsksFirstAsync(a, tool))
                {
                    await RequestApprovalAsync(a, messageId, callId, name, arguments);
                }
                else if (await RunToolAsync(a, tool, messageId, callId, arguments))
                {
                    await LoadToolsAsync(a);
                }

                continue;
            }

            var approval = await FindApprovalAsync(a, (string?)call["approvalId"]);
            switch (approval.Status)
            {
                case "approved":
                    if (await RunToolAsync(a, tool, messageId, callId, arguments))
                    {
                        await LoadToolsAsync(a);
                    }

                    break;
                case "denied":
                    await SetCallAsync(a, messageId, callId, c => Finish(c, CallDenied, DeniedResult));
                    break;
                default:
                    // The approval model gets one try for each call. When it is not sure, a person decides.
                    // A tool with AsksFirst skips the approval model. A person decides.
                    if (!tool.AsksFirst && a.Judged.Add(callId) && await JudgeAsync(a, name, arguments, approval.Id))
                    {
                        break;
                    }

                    if (await ParkAsync(a))
                    {
                        return CallsState.Parked;
                    }

                    break;
            }
        }
    }

    private async Task<(Guid MessageId, JObject? Call)> NextCallAsync(Attempt a)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AutobotsDbContext>();
        var last = await db.Messages
            .Where(m => m.RunId == a.RunId && m.Role == "bot")
            .OrderByDescending(m => m.Seq)
            .FirstOrDefaultAsync(a.Token);
        var call = last?.Blocks.OfType<JObject>()
            .FirstOrDefault(b => (string?)b["type"] == "tool_call" && (string?)b["status"] is CallPending or CallAwaiting);
        return (last?.Id ?? Guid.Empty, call is null ? null : (JObject)call.DeepClone());
    }

    private async Task<Approval> FindApprovalAsync(Attempt a, string? approvalId)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AutobotsDbContext>();
        var id = Guid.Parse(approvalId ?? throw new InvalidOperationException("A call that waits has no approval."));
        return await db.Approvals.AsNoTracking().FirstAsync(x => x.Id == id, a.Token);
    }

    private async Task<bool> AsksFirstAsync(Attempt a, ITool tool)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AutobotsDbContext>();
        var row = await db.BotToolSettings.AsNoTracking().FirstOrDefaultAsync(t => t.BotId == a.BotId && t.ToolName == tool.Definition.Name, a.Token);
        if (tool.AsksFirst)
        {
            // A messaging thread uses the rights of the account that connected the bot.
            // Each person in the app writes with those rights, so a tool with AsksFirst always asks there.
            if (await db.MessagingConversations.AnyAsync(c => c.ThreadId == a.ThreadId, a.Token))
            {
                return true;
            }
        }

        return row?.AskFirst ?? tool.AsksFirst;
    }

    private static void Finish(JObject call, string status, ToolOutput output)
    {
        call["status"] = status;
        var result = output.Text;
        call["result"] = result.Length <= MaxResultChars ? result : result[..MaxResultChars];
        if (output.Images is { Count: > 0 })
        {
            // The images stay in the block, so the model reads them in every later turn of this thread.
            call["images"] = new JArray(output.Images.Select(image => Convert.ToBase64String(image)));
        }
    }

    /// <summary>Changes one call block of a message in a guarded write, then tells the clients to read again.</summary>
    private async Task SetCallAsync(Attempt a, Guid messageId, string callId, Action<JObject> change) =>
        await GuardAsync(a, async db =>
        {
            await ChangeCallAsync(db, messageId, callId, change);
            await db.SaveChangesAsync();
            await new PostgresSignalPublisher(db).PublishAsync(ChatTopics.Thread(a.ThreadId), CancellationToken.None);
        });

    private static async Task ChangeCallAsync(AutobotsDbContext db, Guid messageId, string callId, Action<JObject> change)
    {
        var row = await db.Messages.FirstAsync(m => m.Id == messageId);
        var blocks = (JArray)row.Blocks.DeepClone();
        change(blocks.OfType<JObject>().First(b => (string?)b["type"] == "tool_call" && (string?)b["callId"] == callId));
        row.Blocks = blocks;
    }

    // ----- run a tool -----

    private async Task<bool> RunToolAsync(Attempt a, ITool tool, Guid messageId, string callId, JObject arguments)
    {
        if (tool is EnterComputerModeTool)
        {
            // Computer mode is a nested loop on the computer-use model, not one tool call.
            return await RunComputerModeAsync(a, messageId, callId, arguments);
        }

        string status;
        ToolOutput output;
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(a.Token);
            limit.CancelAfter(tool.Timeout ?? options.ToolTimeout);
            var context = new ToolContext(scope.ServiceProvider, a.SpaceId, a.BotId, a.ThreadId, a.AccountId);
            output = await tool.RunAsync(arguments, context, limit.Token);
            status = CallDone;
        }
        catch (ToolInputException e)
        {
            (status, output) = (CallError, e.Message);
        }
        catch (OperationCanceledException) when (!a.Token.IsCancellationRequested)
        {
            (status, output) = (CallError, "The tool took too long.");
        }
        catch (Exception e) when (e is not (OperationCanceledException or OutOfMemoryException))
        {
            LogToolFailed(logger, a.RunId, tool.Definition.Name, e);
            (status, output) = (CallError, "The tool failed.");
        }

        await SetCallAsync(a, messageId, callId, c => Finish(c, status, output));
        return output.ToolsChanged;
    }

    // ----- computer mode -----

    /// <summary>
    /// Runs the nested computer-mode loop: the computer-use model works on the screen with the screen
    /// tools until it calls <c>leave_computer_mode</c> or reaches the round limit. The calls skip the
    /// approval flow: only screen tools run here, and they act on the bot's own screen. The summary
    /// of the loop becomes the result of the <c>enter_computer_mode</c> call of the main model.
    /// </summary>
    private async Task<bool> RunComputerModeAsync(Attempt a, Guid messageId, string callId, JObject arguments)
    {
        var goal = ((string?)arguments["goal"])?.Trim();
        if (string.IsNullOrEmpty(goal))
        {
            await SetCallAsync(a, messageId, callId, c => Finish(c, CallError, "The argument goal is needed."));
            return false;
        }

        var computerUse = a.ComputerUse;
        if (computerUse is null)
        {
            await SetCallAsync(a, messageId, callId, c => Finish(c, CallError, "No computer-use model is set. Choose one in the model settings."));
            return false;
        }

        var changed = false;
        List<ChatMessage> chat =
        [
            new(ChatRole.System, ComputerModePrompts.System),
            new(ChatRole.User, ComputerModePrompts.Goal(goal)),
        ];
        var tools = a.ComputerModeTools;
        var declarations = tools.Select(t => AIFunctionFactory.CreateDeclaration(
            t.Definition.Name, t.Definition.Description, JsonElement.Parse(t.Definition.ParametersSchema))).ToList();

        for (var round = 1; round <= options.MaxToolRounds; round++)
        {
            a.Token.ThrowIfCancellationRequested();
            var response = await computerUse.Client.GetResponseAsync(chat, new ChatOptions { Tools = [.. declarations] }, a.Token);
            var calls = response.Messages.SelectMany(m => m.Contents.OfType<FunctionCallContent>()).ToList();
            if (calls.Count == 0)
            {
                // The model answered without a call. Its words are the summary.
                var answer = string.Concat(response.Messages.SelectMany(m => m.Contents.OfType<TextContent>()).Select(c => c.Text));
                await SetCallAsync(a, messageId, callId, c => Finish(c, CallDone, answer));
                return changed;
            }

            chat.Add(new ChatMessage(ChatRole.Assistant, response.Messages.SelectMany(m => m.Contents).ToList()));
            var results = new List<AIContent>();
            foreach (var call in calls)
            {
                if (call.Name == LeaveComputerModeTool.ToolName)
                {
                    var summary = SummaryOf(call);
                    await SetCallAsync(a, messageId, callId, c => Finish(c, CallDone, summary));
                    return changed;
                }

                if (tools.FirstOrDefault(t => t.Definition.Name == call.Name) is not { } tool)
                {
                    results.Add(new FunctionResultContent(call.CallId, "This tool is not available."));
                    continue;
                }

                var callArguments = call.Arguments is null ? new JObject() : JObject.Parse(JsonSerializer.Serialize(call.Arguments));
                var (text, image, toolsChanged) = await RunNestedToolAsync(a, tool, callArguments);
                if (toolsChanged)
                {
                    changed = true;
                    await LoadToolsAsync(a);
                    tools = a.ComputerModeTools;
                    declarations = tools.Select(t => AIFunctionFactory.CreateDeclaration(
                        t.Definition.Name, t.Definition.Description, JsonElement.Parse(t.Definition.ParametersSchema))).ToList();
                }

                List<AIContent> contents = [new TextContent(text)];
                if (image is not null)
                {
                    contents.Add(new DataContent(image, "image/png"));
                }

                results.Add(new FunctionResultContent(call.CallId, contents));
            }

            chat.Add(new ChatMessage(ChatRole.Tool, results));
        }

        await SetCallAsync(a, messageId, callId, c => Finish(c, CallDone, "The screen work ended after many rounds without a summary."));
        return changed;
    }

    private static string SummaryOf(FunctionCallContent call)
    {
        if (call.Arguments is not null && call.Arguments.TryGetValue("summary", out var summary) && summary is { } value)
        {
            var text = value.ToString() ?? "";
            return text.Length > 0 ? text : "The screen work is done.";
        }

        return "The screen work is done.";
    }

    /// <summary>Runs one tool call of the nested loop. The call does not write a call block: the loop keeps its own chat.</summary>
    private async Task<(string Text, byte[]? Image, bool ToolsChanged)> RunNestedToolAsync(Attempt a, ITool tool, JObject arguments)
    {
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(a.Token);
            limit.CancelAfter(tool.Timeout ?? options.ToolTimeout);
            var context = new ToolContext(scope.ServiceProvider, a.SpaceId, a.BotId, a.ThreadId, a.AccountId);
            var output = await tool.RunAsync(arguments, context, limit.Token);
            return (output.Text, output.Images is { Count: > 0 } ? output.Images[0] : null, output.ToolsChanged);
        }
        catch (ToolInputException e)
        {
            return (e.Message, null, false);
        }
        catch (OperationCanceledException) when (!a.Token.IsCancellationRequested)
        {
            return ("The tool took too long.", null, false);
        }
        catch (Exception e) when (e is not (OperationCanceledException or OutOfMemoryException))
        {
            LogToolFailed(logger, a.RunId, tool.Definition.Name, e);
            return ("The tool failed.", null, false);
        }
    }

    // ----- approvals -----

    /// <summary>Opens an approval for the call. The block and the approval row change in one transaction.</summary>
    private async Task RequestApprovalAsync(Attempt a, Guid messageId, string callId, string toolName, JObject arguments) =>
        await GuardAsync(a, async db =>
        {
            var approval = new Approval { SpaceId = a.SpaceId, RunId = a.RunId, ToolName = toolName, Arguments = (JObject)arguments.DeepClone(), CallId = callId };
            db.Approvals.Add(approval);
            await ChangeCallAsync(db, messageId, callId, c =>
            {
                c["status"] = CallAwaiting;
                c["approvalId"] = approval.Id.ToString("D");
            });
            await db.SaveChangesAsync();
            await new PostgresSignalPublisher(db).PublishAsync(ChatTopics.Thread(a.ThreadId), CancellationToken.None);
        });

    /// <summary>
    /// Asks the approval model about a call. Returns true when the model decided. Returns false when no approval model is set,
    /// when it fails, or when it is not sure. Then a person decides.
    /// </summary>
    private async Task<bool> JudgeAsync(Attempt a, string toolName, JObject arguments, Guid approvalId)
    {
        ModelClient? judge;
        try
        {
            judge = await clients.CreateAsync(a.SpaceId, a.AccountId, a.BotId, ModelRoles.Approval, PinOf(a.Checkpoint, ModelRoles.Approval), a.Token);
        }
        catch (PermanentRunException)
        {
            return false;
        }

        if (judge is null)
        {
            return false;
        }

        using (judge)
        {
            if (PinOf(a.Checkpoint, ModelRoles.Approval) is null)
            {
                await SavePinAsync(a, ModelRoles.Approval, judge.Pin);
            }

            string answer;
            try
            {
                answer = await AskAsync(judge.Client, toolName, arguments, a.Token);
            }
            catch (Exception e) when (e is not (OperationCanceledException or OutOfMemoryException))
            {
                LogJudgeFailed(logger, a.RunId, e);
                return false;
            }

            var verdict = answer.Trim().ToUpperInvariant() switch
            {
                var v when v.StartsWith("APPROVE", StringComparison.Ordinal) => "approved",
                var v when v.StartsWith("DENY", StringComparison.Ordinal) => "denied",
                _ => null,
            };
            if (verdict is null)
            {
                return false;
            }

            await GuardAsync(a, async db =>
            {
                var row = await db.Approvals.FirstAsync(x => x.Id == approvalId);
                if (row.Status != "pending")
                {
                    return;
                }

                row.Status = verdict;
                row.DecidedBy = "model";
                row.DecidedAt = DateTimeOffset.UtcNow;
                await db.SaveChangesAsync();
            });
            return true;
        }
    }

    private static async Task<string> AskAsync(IChatClient judge, string toolName, JObject arguments, CancellationToken cancellationToken)
    {
        List<ChatMessage> chat =
        [
            new(ChatRole.System, ApprovalPrompts.System),
            new(ChatRole.User, ApprovalPrompts.Request(toolName, arguments.ToString(Newtonsoft.Json.Formatting.None))),
        ];
        var answer = new StringBuilder();
        await foreach (var update in judge.GetStreamingResponseAsync(chat, null, cancellationToken))
        {
            answer.Append(update.Text);
        }

        return answer.ToString();
    }

    /// <summary>
    /// Sets the run to waiting when an approval is still open. The run row is locked, and the person who decides locks it too,
    /// so a decision cannot arrive between the check and the wait. Returns false when no approval is open any more.
    /// </summary>
    private async Task<bool> ParkAsync(Attempt a)
    {
        var parked = false;
        await GuardAsync(a, async db =>
        {
            await db.Database.SqlQuery<Guid>($"SELECT id AS \"Value\" FROM runs WHERE id = {a.RunId} FOR UPDATE").ToListAsync();
            if (!await db.Approvals.AnyAsync(x => x.RunId == a.RunId && x.Status == "pending"))
            {
                return;
            }

            var run = await db.Runs.FirstAsync(r => r.Id == a.RunId);
            run.Status = RunStatus.Waiting;
            run.WakeAt = null;
            run.UpdatedAt = DateTimeOffset.UtcNow;
            await db.SaveChangesAsync();
            // Nothing can work on the run until a person decides, so the backup job has nothing to start.
            await db.RunJobs.Where(j => j.RunId == a.RunId).ExecuteDeleteAsync();
            var signals = new PostgresSignalPublisher(db);
            await signals.PublishAsync(ChatTopics.Thread(a.ThreadId), CancellationToken.None);
            await signals.PublishAsync(ChatTopics.Threads(a.SpaceId, a.AccountId), CancellationToken.None);
            parked = true;
        });
        return parked;
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Tool {Tool} failed in run {RunId}.")]
    private static partial void LogToolFailed(ILogger logger, Guid runId, string tool, Exception e);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The approval model failed in run {RunId}. A person decides.")]
    private static partial void LogJudgeFailed(ILogger logger, Guid runId, Exception e);
}
