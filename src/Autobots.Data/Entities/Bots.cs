using Newtonsoft.Json.Linq;

namespace Autobots.Data.Entities;

public sealed class ModelConnection
{
    public Guid Id { get; set; } = Ids.New();
    /// <summary>Set when a space owns the connection. Exactly one of <see cref="SpaceId"/> and <see cref="AccountId"/> is set.</summary>
    public Guid? SpaceId { get; set; }
    /// <summary>Set when an account owns the connection and can use it in any of its spaces.</summary>
    public Guid? AccountId { get; set; }
    public required string Name { get; set; }
    /// <summary>Provider: <c>anthropic-subscription</c>, <c>github-copilot</c> or <c>openai-compatible</c>.</summary>
    public required string Kind { get; set; }
    public string? BaseUrl { get; set; }
    public string? EncryptedApiKey { get; set; }
    public string? DefaultModelId { get; set; }
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
}

public sealed class ModelSignIn
{
    public Guid Id { get; set; } = Ids.New();
    public Guid AccountId { get; set; }
    public required string Provider { get; set; }
    public required string Name { get; set; }
    public string? DefaultModelId { get; set; }
    public required string EncryptedState { get; set; }
    public required string VerificationUri { get; set; }
    public string? UserCode { get; set; }
    public DateTimeOffset ExpiresAt { get; set; }
    public string Status { get; set; } = "pending";
    public Guid? ConnectionId { get; set; }
    public Guid? LeaseId { get; set; }
    public DateTimeOffset? LeaseExpiresAt { get; set; }
}

/// <summary>The model for one role. A row with <see cref="SpaceId"/> overrides the row with <see cref="AccountId"/>.</summary>
public sealed class ModelRoleAssignment
{
    public Guid Id { get; set; } = Ids.New();
    public Guid? AccountId { get; set; }
    public Guid? SpaceId { get; set; }
    /// <summary>One of <c>main</c>, <c>approval</c>, <c>computer-use</c>.</summary>
    public required string Role { get; set; }
    public Guid ModelConnectionId { get; set; }
    public required string ModelId { get; set; }
}

public sealed class Bot
{
    public Guid Id { get; set; } = Ids.New();
    public Guid SpaceId { get; set; }
    public required string Name { get; set; }
    public string Description { get; set; } = "";
    public string Instructions { get; set; } = "";
    public string Color { get; set; } = "";
    public Guid? ModelConnectionId { get; set; }
    public string? ModelId { get; set; }
    public string? ThinkingLevel { get; set; }
    public Guid? ComputerId { get; set; }
    /// <summary>Whether the bot gets a computer. A bot without one has no computer tools.</summary>
    public bool UsesComputer { get; set; } = true;
    /// <summary>The reference of the image that the person chose for the computer. It never changes. Null means the default image of the server.</summary>
    public string? ComputerImage { get; set; }
    public DateTimeOffset? ArchivedAt { get; set; }
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.UtcNow;
}

public sealed class BotSecret
{
    public Guid Id { get; set; } = Ids.New();
    public Guid BotId { get; set; }
    public required string Name { get; set; }
    public required string EncryptedValue { get; set; }
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
}

public sealed class Skill
{
    public Guid Id { get; set; } = Ids.New();
    public Guid SpaceId { get; set; }
    public required string Name { get; set; }
    /// <summary>When the skill helps. The model reads it to decide when to load the skill.</summary>
    public string Description { get; set; } = "";
    public string Instructions { get; set; } = "";
    /// <summary>Text files of the skill, as objects with <c>path</c> and <c>content</c>.</summary>
    public JArray Files { get; set; } = new();
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
}

public sealed class BotSkill
{
    public Guid BotId { get; set; }
    public Guid SkillId { get; set; }
}

/// <summary>A set of bots of one space that share chats. The bots tag each other in a group chat.</summary>
public sealed class BotGroup
{
    public Guid Id { get; set; } = Ids.New();
    public Guid SpaceId { get; set; }
    public required string Name { get; set; }
    /// <summary>The bot that answers a message with no tag. Null after a delete of that bot.</summary>
    public Guid? LeadBotId { get; set; }
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
}

public sealed class BotGroupMember
{
    public Guid GroupId { get; set; }
    public Guid BotId { get; set; }
}

/// <summary>Marks a tool of a bot as "ask first". A tool without a row runs without a question.</summary>
public sealed class BotToolSetting
{
    public Guid BotId { get; set; }
    public required string ToolName { get; set; }
    public bool AskFirst { get; set; }
}

public sealed class MemoryEntry
{
    public Guid Id { get; set; } = Ids.New();
    public Guid SpaceId { get; set; }
    /// <summary>Null means the fact belongs to the whole space.</summary>
    public Guid? BotId { get; set; }
    public required string Content { get; set; }
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
}

public sealed class Integration
{
    public Guid Id { get; set; } = Ids.New();
    public Guid SpaceId { get; set; }
    public required string Name { get; set; }
    /// <summary>MCP transport: <c>http</c>, <c>stdio</c>, <c>computer</c>, <c>openapi</c> or <c>graphql</c>. A <c>computer</c> server runs on the computer of the bot.</summary>
    public required string Transport { get; set; }
    public string? Url { get; set; }
    public string? EncryptedConfig { get; set; }
    /// <summary>The tool list of a server that runs on a computer. Null for other servers.</summary>
    public JArray? Tools { get; set; }
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
}

public sealed class BotIntegration
{
    public Guid BotId { get; set; }
    public Guid IntegrationId { get; set; }
}

public sealed class Page
{
    public Guid Id { get; set; } = Ids.New();
    public Guid SpaceId { get; set; }
    public Guid? BotId { get; set; }
    /// <summary>The person of the chat that made the page. Only this account sees the page; others need the share link.</summary>
    public Guid? AccountId { get; set; }
    /// <summary>The chat that made the page. The page view shows this chat below the page.</summary>
    public Guid? ThreadId { get; set; }
    public required string Title { get; set; }
    public int CurrentVersion { get; set; }
    /// <summary>Set while the page is shared: anyone with the link <c>/p/&lt;token&gt;</c> can read it.</summary>
    public string? ShareToken { get; set; }
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.UtcNow;
}

public sealed class PageVersion
{
    public Guid Id { get; set; } = Ids.New();
    public Guid PageId { get; set; }
    public int Version { get; set; }
    public required string Content { get; set; }
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
}
