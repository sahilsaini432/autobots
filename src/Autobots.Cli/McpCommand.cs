namespace Autobots.Cli;

/// <summary>Lists integrations and adds an MCP server from an address or a program.</summary>
public static class McpCommand
{
    public static async Task<int> RunAsync(AutobotsApi api, string? spaceName, TextWriter output, CancellationToken cancellationToken)
    {
        foreach (var space in (await api.SpacesAsync(cancellationToken)).Where(s => spaceName is null || string.Equals(s.Name, spaceName, StringComparison.OrdinalIgnoreCase)))
        {
            foreach (var integration in await api.IntegrationsAsync(space.Id, cancellationToken))
            {
                await output.WriteLineAsync(string.Equals(integration.Transport, "computer", StringComparison.OrdinalIgnoreCase)
                    ? $"{space.Name} / {integration.Name} - on the computer of the bot"
                    : integration.Url is { } url
                        ? $"{space.Name} / {integration.Name} - {url}"
                        : $"{space.Name} / {integration.Name}");
            }
        }

        return 0;
    }

    public static async Task<int> RunAsync(AutobotsApi api, string name, string? url, string? command, IReadOnlyList<string> args, IReadOnlyList<string> headers, IReadOnlyList<string> env, string? botName, string? spaceName, TextWriter output, TextWriter errors, CancellationToken cancellationToken)
    {
        var hasUrl = !string.IsNullOrWhiteSpace(url);
        var hasCommand = !string.IsNullOrWhiteSpace(command);
        if (hasUrl == hasCommand)
        {
            throw new CliException("Give exactly one of --url or --command.");
        }

        if (headers.Count > 0 && !hasUrl)
        {
            throw new CliException("Headers need --url.");
        }

        if (env.Count > 0 && !hasCommand)
        {
            throw new CliException("Environment variables need --command.");
        }

        if (args.Count > 0 && !hasCommand)
        {
            throw new CliException("Arguments need --command.");
        }

        var headerValues = ResolveHeaders(headers);
        var envValues = ResolveEnv(env);

        Guid spaceId;
        Guid? botId = null;
        if (botName is not null)
        {
            (spaceId, var foundBot) = await AutobotsApi.FindBotAsync(api, botName, spaceName, cancellationToken);
            botId = foundBot;
        }
        else
        {
            spaceId = (await AutobotsApi.ResolveSpaceAsync(api, spaceName, cancellationToken)).Id;
        }

        var created = await api.CreateIntegrationAsync(
            spaceId,
            name,
            hasUrl ? "http" : "computer",
            hasUrl ? url!.Trim() : null,
            hasCommand ? command!.Trim() : null,
            hasCommand && args.Count > 0 ? args.ToList() : null,
            hasCommand && envValues.Count > 0 ? envValues : null,
            hasUrl && headerValues.Count > 0 ? headerValues : null,
            cancellationToken);
        await output.WriteLineAsync(created.Name);

        if (botName is null && !hasUrl)
        {
            return 0;
        }

        if (botId is { } bot)
        {
            await api.AttachIntegrationAsync(spaceId, bot, created.Id, cancellationToken);
        }

        var test = await api.TestIntegrationAsync(spaceId, created.Id, cancellationToken);
        switch (test.Status)
        {
            case "ok":
                foreach (var tool in test.Tools)
                {
                    await output.WriteLineAsync(tool);
                }

                return 0;
            case "needs-auth":
                await output.WriteLineAsync($"Open {api.Server}/integrations/{created.Id} to sign in.");
                return 0;
            default:
                await errors.WriteLineAsync($"The test failed: {test.Error ?? "The server did not answer."}");
                await errors.WriteLineAsync("The integration stays.");
                return 1;
        }
    }

    private static Dictionary<string, string> ResolveHeaders(IReadOnlyList<string> headers)
    {
        var result = new Dictionary<string, string>();
        foreach (var raw in headers)
        {
            var index = raw.IndexOf('=');
            if (index <= 0)
            {
                throw new CliException("Give each header as Name=<variable>.");
            }

            var headerName = raw[..index].Trim();
            var parts = raw[(index + 1)..].Split([' ', '\t'], StringSplitOptions.RemoveEmptyEntries);
            if (headerName.Length == 0 || parts.Length == 0)
            {
                throw new CliException("Give each header as Name=<variable>.");
            }

            var value = ReadVariable(parts[^1]);
            result[headerName] = parts.Length == 1 ? value : string.Join(' ', parts[..^1]) + " " + value;
        }

        return result;
    }

    private static Dictionary<string, string> ResolveEnv(IReadOnlyList<string> env)
    {
        var result = new Dictionary<string, string>();
        foreach (var raw in env)
        {
            var index = raw.IndexOf('=');
            var name = (index < 0 ? raw : raw[..index]).Trim();
            var variable = (index < 0 ? name : raw[(index + 1)..]).Trim();
            if (name.Length == 0 || variable.Length == 0)
            {
                throw new CliException("Give each environment variable as NAME or NAME=<variable>.");
            }

            result[name] = ReadVariable(variable);
        }

        return result;
    }

    private static string ReadVariable(string name) =>
        Environment.GetEnvironmentVariable(name) ?? throw new CliException($"The environment variable {name} does not exist.");
}
