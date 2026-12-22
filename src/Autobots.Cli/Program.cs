using System.CommandLine;
using Autobots.Cli;

var server = new Option<string?>("--server") { Description = "The address of the Autobots web app." };
var device = new Option<bool>("--device") { Description = "Sign in with a code that you enter in the web app." };
var login = new Command("login", "Sign in with an API key (read from a prompt or standard input) or with --device.") { server, device };
login.SetAction((parse, ct) => Run(() => LoginCommand.RunAsync(CliConfig.DefaultPath, parse.GetValue(server), parse.GetValue(device), Console.In, Console.Out, ct)));

var logout = new Command("logout", "Remove the API key from this computer.");
logout.SetAction(_ =>
{
    CliConfig.Delete(CliConfig.DefaultPath);
    Console.WriteLine("Signed out. The API key works until you revoke it in Settings > API keys.");
    return 0;
});

var spaceOption = new Option<string?>("--space") { Description = "The name of the space." };
var bots = new Command("bots", "List the bots.") { spaceOption };
bots.SetAction((parse, ct) => Run(async () =>
{
    var config = CliConfig.Require(CliConfig.DefaultPath);
    using var api = new AutobotsApi(config.Server, config.ApiKey);
    var spaceName = parse.GetValue(spaceOption);
    foreach (var space in (await api.SpacesAsync(ct)).Where(s => spaceName is null || string.Equals(s.Name, spaceName, StringComparison.OrdinalIgnoreCase)))
    {
        foreach (var bot in await api.BotsAsync(space.Id, ct))
        {
            Console.WriteLine(string.IsNullOrWhiteSpace(bot.Description) ? $"{space.Name} / {bot.Name}" : $"{space.Name} / {bot.Name} - {bot.Description}");
        }
    }

    return 0;
}));

var botArgument = new Argument<string>("bot") { Description = "The name of the bot." };
var messageArgument = new Argument<string>("message") { Description = "The message to send." };
var chat = new Command("chat", "Send a message to a bot and show the reply while the bot writes it.") { botArgument, messageArgument, spaceOption };
chat.SetAction((parse, ct) => Run(() => ChatCommand.RunAsync(
    CliConfig.Require(CliConfig.DefaultPath), parse.GetValue(botArgument)!, parse.GetValue(spaceOption), parse.GetValue(messageArgument)!, Console.Out, Console.Error, ct)));

var botOption = new Option<string?>("--bot") { Description = "The name of the bot." };

var skillsList = new Command("list", "List the skills.") { spaceOption };
skillsList.SetAction((parse, ct) => Run(() => RunWithApi((api, token) => SkillsCommand.RunAsync(api, parse.GetValue(spaceOption), Console.Out, token), ct)));
var sourceArgument = new Argument<string>("source") { Description = "A folder, a .zip file, or a GitHub repository." };
var skillsAdd = new Command("add", "Add the skills of a folder, a .zip file, or a GitHub repository.") { sourceArgument, botOption, spaceOption };
skillsAdd.SetAction((parse, ct) => Run(() => RunWithApi((api, token) => SkillsCommand.RunAsync(api, parse.GetValue(sourceArgument)!, parse.GetValue(botOption), parse.GetValue(spaceOption), Console.Out, Console.Error, token), ct)));
var skills = new Command("skills", "List and add skills.") { skillsList, skillsAdd };

var mcpList = new Command("list", "List the integrations.") { spaceOption };
mcpList.SetAction((parse, ct) => Run(() => RunWithApi((api, token) => McpCommand.RunAsync(api, parse.GetValue(spaceOption), Console.Out, token), ct)));
var mcpName = new Argument<string>("name") { Description = "The name of the server." };
var urlOption = new Option<string?>("--url") { Description = "The address of a remote MCP server." };
var commandOption = new Option<string?>("--command") { Description = "The program of a server on the computer of the bot." };
var argOption = new Option<string[]>("--arg") { Description = "An argument for --command." };
var headerOption = new Option<string[]>("--header") { Description = "A header as Name=<variable>, or Name=<prefix> <variable>." };
var envOption = new Option<string[]>("--env") { Description = "An environment variable as NAME, or NAME=<variable>." };
var mcpAdd = new Command("add", "Add an MCP server.") { mcpName, urlOption, commandOption, argOption, headerOption, envOption, botOption, spaceOption };
mcpAdd.SetAction((parse, ct) => Run(() => RunWithApi((api, token) => McpCommand.RunAsync(api, parse.GetValue(mcpName)!, parse.GetValue(urlOption), parse.GetValue(commandOption), parse.GetValue(argOption) ?? [], parse.GetValue(headerOption) ?? [], parse.GetValue(envOption) ?? [], parse.GetValue(botOption), parse.GetValue(spaceOption), Console.Out, Console.Error, token), ct)));
var mcp = new Command("mcp", "List and add MCP servers.") { mcpList, mcpAdd };

var root = new RootCommand("Use Autobots from a terminal.") { login, logout, bots, chat, skills, mcp };
return await root.Parse(args).InvokeAsync();

static async Task<int> RunWithApi(Func<AutobotsApi, CancellationToken, Task<int>> action, CancellationToken cancellationToken)
{
    var config = CliConfig.Require(CliConfig.DefaultPath);
    using var api = new AutobotsApi(config.Server, config.ApiKey);
    return await action(api, cancellationToken);
}

static async Task<int> Run(Func<Task<int>> action)
{
    try
    {
        return await action();
    }
    catch (CliException e)
    {
        await Console.Error.WriteLineAsync(e.Message);
        return 1;
    }
    catch (HttpRequestException e)
    {
        await Console.Error.WriteLineAsync($"The server cannot be reached: {e.Message}");
        return 1;
    }
    catch (TaskCanceledException e) when (e.InnerException is TimeoutException)
    {
        await Console.Error.WriteLineAsync("The server did not answer in time.");
        return 1;
    }
}
