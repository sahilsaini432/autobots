using System.Diagnostics;
using System.Text;
using Autobots.Agent.Computers;
using Autobots.Data.Persistence;
using Autobots.Models;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Newtonsoft.Json.Linq;

namespace Autobots.Agent.Tools;

/// <summary>Base of the tools that use the computer of a bot. They are off when the host has no provider.</summary>
public abstract class ComputerTool(SandboxHost host) : IComputerTool
{
    public abstract ToolDefinition Definition { get; }

    public virtual bool IsAvailable => host.Provider is not null;

    /// <summary>The host of the process: the provider of the computers, or null when computers are off.</summary>
    protected SandboxHost Host => host;

    public async Task<ToolOutput> RunAsync(JObject arguments, ToolContext context, CancellationToken cancellationToken)
    {
        var computers = context.Services.GetRequiredService<ComputerService>();
        var computer = await computers.OpenAsync(context.BotId, cancellationToken);
        using var span = AgentTelemetry.Source.StartActivity($"sandbox.{Definition.Name}");
        span?.SetTag("sandbox.handle", computer.Handle);
        span?.SetTag("sandbox.provider", computer.Provider.Id);
        try
        {
            return await RunAsync(arguments, computer, context, cancellationToken);
        }
        finally
        {
            await computers.TouchAsync(computer.ComputerId, CancellationToken.None);
        }
    }

    protected abstract Task<ToolOutput> RunAsync(JObject arguments, OpenComputer computer, ToolContext context, CancellationToken cancellationToken);

    protected static string Required(JObject arguments, string name) =>
        ((string?)arguments[name]) is { Length: > 0 } value ? value : throw new ToolInputException($"The argument {name} is needed.");

    /// <summary>A relative path starts in the workspace. The "./" keeps a name that starts with "-" from being read as an option.</summary>
    protected static string Resolve(string path) =>
        path.StartsWith('/') || path == "." || path.StartsWith("./", StringComparison.Ordinal) ? path : "./" + path;
}

/// <summary>Runs a shell command in the computer of the bot.</summary>
public sealed partial class ShellTool(SandboxHost host, ILogger<ShellTool> logger) : ComputerTool(host)
{
    public ShellTool(SandboxHost host) : this(host, Microsoft.Extensions.Logging.Abstractions.NullLogger<ShellTool>.Instance)
    {
    }

    public const int DefaultSeconds = 120;
    public const int MaxSeconds = 300;
    public const int MaxOutputChars = 16000;

    public override ToolDefinition Definition => ShellDefinition.Value;

    protected override async Task<ToolOutput> RunAsync(JObject arguments, OpenComputer computer, ToolContext context, CancellationToken cancellationToken)
    {
        var command = Required(arguments, "command");
        var seconds = Math.Clamp((int?)arguments["timeout_seconds"] ?? DefaultSeconds, 1, MaxSeconds);
        var db = context.Services.GetRequiredService<AutobotsDbContext>();
        var protector = context.Services.GetRequiredService<SecretProtector>();
        var secrets = await BotSecrets.ValuesAsync(db, protector, context.BotId, cancellationToken);
        Dictionary<string, string> mcpValues = [];
        try
        {
            mcpValues = await context.Services.GetRequiredService<ComputerServers>().EnvironmentAsync(context.BotId, cancellationToken);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            LogServerEnvironmentFailed(logger, context.BotId, e);
        }

        // The secrets go to the command as environment variables, and their values stay out of the output.
        // A bot secret with the same name wins over a server variable.
        Dictionary<string, string>? environment = new(StringComparer.Ordinal);
        foreach (var (name, value) in mcpValues)
        {
            environment[name] = value;
        }

        foreach (var (name, value) in secrets)
        {
            environment[name] = value;
        }

        if (environment.Count == 0)
        {
            environment = null;
        }
        // The traceparent lets a program in the computer join the trace of this call.
        if (Activity.Current is { } span)
        {
            environment ??= [];
            environment["TRACEPARENT"] = span.Id!;
        }

        // A program with a window opens on the screen of the bot. The image default display :1 does not run in these computers.
        if (computer.Provider is IScreenProvider screens)
        {
            var screen = (await screens.ListScreensAsync(computer.Handle, cancellationToken)).FirstOrDefault(s => s.BotId == context.BotId);
            if (screen is not null)
            {
                environment ??= [];
                environment["DISPLAY"] = $":{screen.Display}";
            }
        }

        var cwd = (string?)arguments["cwd"];
        // The folder goes in as $1, not in the script, so no quoting problem can occur.
        string[] argv = string.IsNullOrWhiteSpace(cwd)
            ? ["timeout", "-k", "2", seconds.ToString(), "sh", "-c", Logged(command)]
            : ["timeout", "-k", "2", seconds.ToString(), "sh", "-c", "cd -- \"$1\" || exit 1; " + Logged(command), "sh", HomePath(cwd)];
        var result = await computer.Provider.ExecAsync(computer.Handle, argv, environment, cancellationToken);

        var hidden = new List<string>(secrets.Values);
        hidden.AddRange(mcpValues.Values);
        foreach (var value in hidden.ToList())
        {
            if (value.StartsWith("Bearer ", StringComparison.Ordinal))
            {
                hidden.Add(value["Bearer ".Length..]);
            }
        }

        var text = new StringBuilder();
        // Redact before Clip, so a cut cannot split a secret value into a piece that stays shown.
        text.Append(Clip(BotSecrets.Redact(result.Output, hidden)));
        if (result.Error.Length > 0)
        {
            text.Append(text.Length > 0 ? "\n[stderr]\n" : "[stderr]\n").Append(Clip(BotSecrets.Redact(result.Error, hidden)));
        }

        // timeout exits with 124 when the command ran too long, and 137 when it had to kill it.
        text.Append(result.ExitCode is 124 or 137
            ? $"\n[The command stopped after {seconds} seconds.]"
            : $"\n[exit code {result.ExitCode}]");
        return text.ToString().Trim();
    }

    /// <summary>Keeps the start and the end of long output. The end of a build log has the error.</summary>
    private static string Clip(string text) =>
        text.Length <= MaxOutputChars
            ? text.TrimEnd()
            : text[..(MaxOutputChars / 2)] + "\n[... output cut ...]\n" + text[^(MaxOutputChars / 2)..].TrimEnd();

    /// <summary>
    /// Puts a log line before the command, so the console log of the computer shows what ran.
    /// The line goes to <c>/proc/1/fd/1</c>, the stdout of the container, which the dashboard streams.
    /// A failure to write the line never changes the result of the command.
    /// </summary>
    private static string Logged(string command)
    {
        // A newline would split the line in the log.
        var shown = command.Replace('\n', ' ').Replace('\r', ' ');
        // Single quotes keep the text literal. An embedded quote closes, escapes and reopens the quote.
        var quoted = "'" + shown.Replace("'", "'\\''") + "'";
        return $"printf '[autobots %s] %s\\n' \"$(date -u +%Y-%m-%dT%H:%M:%SZ)\" {quoted} >> /proc/1/fd/1 2>/dev/null || true; {command}";
    }

    /// <summary>The command starts in the home folder, so "~" is "." and "~/x" is "x". A relative path works as is.</summary>
    private static string HomePath(string cwd) =>
        cwd == "~" ? "." : cwd.StartsWith("~/", StringComparison.Ordinal) ? cwd[2..] : cwd;

    [LoggerMessage(Level = LogLevel.Warning, Message = "Cannot read the server environment of bot {BotId}.")]
    private static partial void LogServerEnvironmentFailed(ILogger logger, Guid botId, Exception exception);
}

public sealed class ReadFileTool(SandboxHost host) : ComputerTool(host)
{
    public override ToolDefinition Definition => ReadFileDefinition.Value;

    protected override async Task<ToolOutput> RunAsync(JObject arguments, OpenComputer computer, ToolContext context, CancellationToken cancellationToken)
    {
        var offset = Math.Max(1, (int?)arguments["offset"] ?? 1);
        var limit = Math.Clamp((int?)arguments["limit"] ?? SandboxFiles.MaxReadLines, 1, SandboxFiles.MaxReadLines);
        return await SandboxFiles.ReadAsync(computer.Provider, computer.Handle, Resolve(Required(arguments, "path")), offset, limit, cancellationToken);
    }
}

public sealed class WriteFileTool(SandboxHost host) : ComputerTool(host)
{
    public override ToolDefinition Definition => WriteFileDefinition.Value;

    protected override async Task<ToolOutput> RunAsync(JObject arguments, OpenComputer computer, ToolContext context, CancellationToken cancellationToken)
    {
        var path = Resolve(Required(arguments, "path"));
        var content = (string?)arguments["content"] ?? throw new ToolInputException("The argument content is needed.");
        await SandboxFiles.WriteAsync(computer.Provider, computer.Handle, path, content, cancellationToken);
        return $"Wrote {Encoding.UTF8.GetByteCount(content)} bytes to {path}.";
    }
}

public sealed class ListFilesTool(SandboxHost host) : ComputerTool(host)
{
    public override ToolDefinition Definition => ListFilesDefinition.Value;

    protected override async Task<ToolOutput> RunAsync(JObject arguments, OpenComputer computer, ToolContext context, CancellationToken cancellationToken)
    {
        var path = Resolve(((string?)arguments["path"]) is { Length: > 0 } given ? given : ".");
        var entries = await SandboxFiles.ListAsync(computer.Provider, computer.Handle, path, cancellationToken);
        return entries.Count == 0
            ? "The folder is empty."
            : string.Join('\n', entries.Select(e => e.IsDirectory ? e.Name + "/" : $"{e.Name} ({e.Size} bytes)"));
    }
}
