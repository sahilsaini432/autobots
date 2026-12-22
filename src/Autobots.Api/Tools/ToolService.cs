using Autobots.Agent;
using Autobots.Agent.Tools;
using Autobots.Auth;
using Autobots.Data.Entities;
using Autobots.Data.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Autobots.Api.Tools;

public sealed record ToolDto(string Name, string Description, bool Available, bool AskFirst);

public sealed record ToolSettingRequest(bool? AskFirst);

public sealed record ApprovalResultDto(string Id, string Status);

/// <summary>The tools of a bot, and the decisions of a person on tool calls.</summary>
internal sealed class ToolService(AutobotsDbContext db, ToolRegistry registry, ISignalPublisher signals, RunOptions runOptions, IRunWaker runs)
{
    public async Task<List<ToolDto>> ListAsync(Guid spaceId, Guid botId, CancellationToken ct)
    {
        var usesComputer = await RequireBotAsync(spaceId, botId, ct);
        var settings = await db.BotToolSettings.Where(t => t.BotId == botId).ToDictionaryAsync(t => t.ToolName, t => t.AskFirst, ct);
        // The tools of the integrations come after the tools of the process. A server that is down gives no tools.
        var integrationTools = (await registry.ForBotAsync(botId, usesComputer, false, ct)).Where(t => t is McpTool or ComputerMcpTool);
        return [.. registry.All.Where(t => usesComputer || t is not IComputerTool).Concat(integrationTools).Select(t => new ToolDto(t.Definition.Name, t.Definition.Description, t.IsAvailable, settings.TryGetValue(t.Definition.Name, out var askFirst) ? askFirst : t.AsksFirst))];
    }

    public async Task<ToolDto> SetAsync(Guid spaceId, Guid botId, string name, ToolSettingRequest request, CancellationToken ct)
    {
        var usesComputer = await RequireBotAsync(spaceId, botId, ct);
        var tool = registry.All.Concat((await registry.ForBotAsync(botId, usesComputer, false, ct)).Where(t => t is McpTool or ComputerMcpTool)).FirstOrDefault(t => t.Definition.Name == name)
            ?? throw new NotFoundException("This tool does not exist.");
        if (request.AskFirst is not { } askFirst)
        {
            throw new InvalidRequestException("Say if the bot asks first: askFirst is true or false.");
        }

        var row = await db.BotToolSettings.FirstOrDefaultAsync(t => t.BotId == botId && t.ToolName == name, ct);
        if (row is null)
        {
            db.BotToolSettings.Add(new BotToolSetting { BotId = botId, ToolName = name, AskFirst = askFirst });
        }
        else
        {
            row.AskFirst = askFirst;
        }

        await db.SaveChangesAsync(ct);
        return new ToolDto(name, tool.Definition.Description, tool.IsAvailable, askFirst);
    }

    public async Task<ApprovalResultDto> DecideAsync(Guid spaceId, Guid accountId, Guid approvalId, bool approve, CancellationToken ct)
    {
        var wake = await ApprovalDecisions.DecideAsync(db, signals, runOptions, spaceId, accountId, approvalId, approve, ct);
        if (wake is { } runId)
        {
            // The run starts here at once. The backup job in the same transaction covers a crash before this line.
            runs.Wake(runId);
        }

        return new ApprovalResultDto(approvalId.ToString(), approve ? "approved" : "denied");
    }

    /// <summary>Returns whether the bot has a computer.</summary>
    private async Task<bool> RequireBotAsync(Guid spaceId, Guid botId, CancellationToken ct) =>
        await db.Bots.Where(b => b.Id == botId && b.SpaceId == spaceId && b.ArchivedAt == null).Select(b => (bool?)b.UsesComputer).FirstOrDefaultAsync(ct)
        ?? throw new NotFoundException("This bot does not exist.");
}
