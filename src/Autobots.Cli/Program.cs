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

var root = new RootCommand("Use Autobots from a terminal.") { login, logout, bots, chat };
return await root.Parse(args).InvokeAsync();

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
}
