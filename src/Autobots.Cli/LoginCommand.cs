using System.Text;

namespace Autobots.Cli;

/// <summary>Signs the CLI in with an API key or a device code, and keeps the key in the config file.</summary>
public static class LoginCommand
{
    public static async Task<int> RunAsync(string configPath, string? server, bool device, TextReader input, TextWriter output, CancellationToken cancellationToken)
    {
        server ??= CliConfig.Load(configPath)?.Server
            ?? throw new CliException("Give the address of the web app: autobots login --server https://autobots.example.com");
        server = AutobotsApi.NormalizeServer(server);

        var key = device ? await DeviceKeyAsync(server, output, cancellationToken) : ReadKey(input, output);
        using var api = new AutobotsApi(server, key);
        var who = await api.MeAsync(cancellationToken);
        new CliConfig(server, key).Save(configPath);
        await output.WriteLineAsync($"Signed in as {who}.");
        return 0;
    }

    private static async Task<string> DeviceKeyAsync(string server, TextWriter output, CancellationToken cancellationToken)
    {
        using var api = new AutobotsApi(server, null);
        var start = await api.StartDeviceLoginAsync(cancellationToken);
        await output.WriteLineAsync($"Open {server}{start.VerificationPath} and enter the code {start.UserCode}.");
        var until = DateTimeOffset.UtcNow.AddSeconds(start.ExpiresIn);
        // Each request waits on the server until the code is allowed or denied, or for at most 50 seconds.
        while (DateTimeOffset.UtcNow < until)
        {
            if (await api.DeviceTokenAsync(start.DeviceCode, cancellationToken) is { } key)
            {
                return key;
            }
        }

        throw new CliException("The code expired. Run: autobots login --device");
    }

    /// <summary>Reads the key from standard input when it is redirected, or from a prompt that does not show the key.</summary>
    private static string ReadKey(TextReader input, TextWriter output)
    {
        string? key;
        if (Console.IsInputRedirected || !ReferenceEquals(input, Console.In))
        {
            key = input.ReadLine();
        }
        else
        {
            output.Write("API key (from Settings > API keys): ");
            var text = new StringBuilder();
            while (Console.ReadKey(intercept: true) is var press && press.Key != ConsoleKey.Enter)
            {
                if (press.Key == ConsoleKey.Backspace)
                {
                    text.Length = Math.Max(0, text.Length - 1);
                }
                else if (!char.IsControl(press.KeyChar))
                {
                    text.Append(press.KeyChar);
                }
            }

            output.WriteLine();
            key = text.ToString();
        }

        return string.IsNullOrWhiteSpace(key) ? throw new CliException("No API key was given.") : key.Trim();
    }
}
