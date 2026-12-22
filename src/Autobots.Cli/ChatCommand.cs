using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.Extensions.DependencyInjection;

namespace Autobots.Cli;

/// <summary>Sends one message to a bot and prints the reply while the bot writes it.</summary>
public static class ChatCommand
{
    public const int Done = 0;
    public const int Failed = 1;
    public const int WaitsForApproval = 2;
    public const int Stopped = 130;

    public static async Task<int> RunAsync(CliConfig config, string botName, string? spaceName, string text, TextWriter output, TextWriter errors, CancellationToken cancellationToken)
    {
        using var api = new AutobotsApi(config.Server, config.ApiKey);
        var (spaceId, botId) = await AutobotsApi.FindBotAsync(api, botName, spaceName, cancellationToken);
        var threadId = await api.CreateThreadAsync(spaceId, botId, cancellationToken);

        // One waiting wake-up is enough: each read takes all the changes since the last read.
        using var changed = new SemaphoreSlim(0, 1);
        void Wake()
        {
            try
            {
                changed.Release();
            }
            catch (SemaphoreFullException)
            {
                // A wake-up already waits.
            }
        }

        var topic = $"thread:{threadId:D}";
        await using var hub = new HubConnectionBuilder()
            .WithUrl(config.Server + "/hubs/chat", options => options.AccessTokenProvider = () => Task.FromResult<string?>(config.ApiKey))
            .AddNewtonsoftJsonProtocol()
            .WithAutomaticReconnect()
            .Build();
        hub.On<string>("changed", _ => Wake());
        hub.On("resync", Wake);
        hub.Reconnected += async _ =>
        {
            await hub.InvokeAsync("Subscribe", topic, CancellationToken.None);
            Wake();
        };
        await hub.StartAsync(cancellationToken);
        await hub.InvokeAsync("Subscribe", topic, cancellationToken);

        var afterSeq = await api.SendMessageAsync(spaceId, threadId, text, cancellationToken);
        var printer = new ReplyPrinter();
        try
        {
            while (true)
            {
                // The state is read before the messages, so the text of a run that just ended is all there.
                var (status, error) = await api.RunStateAsync(spaceId, threadId, cancellationToken);
                var (reply, notes) = printer.Next(await api.MessagesAfterAsync(spaceId, threadId, afterSeq, cancellationToken));
                foreach (var note in notes)
                {
                    await errors.WriteLineAsync(note);
                }

                await output.WriteAsync(reply);
                switch (status)
                {
                    case "completed" or "none":
                        await output.WriteLineAsync();
                        return Done;
                    case "failed":
                        await output.WriteLineAsync();
                        await errors.WriteLineAsync($"The reply failed: {error ?? "no reason given"}");
                        return Failed;
                    case "cancelled":
                        await output.WriteLineAsync();
                        await errors.WriteLineAsync("The reply was stopped.");
                        return Stopped;
                    case "waiting":
                        await output.WriteLineAsync();
                        await errors.WriteLineAsync("The bot waits for your approval. Open the chat in the web app to allow or deny it.");
                        return WaitsForApproval;
                }

                await changed.WaitAsync(cancellationToken);
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            await api.StopRunAsync(spaceId, threadId, CancellationToken.None);
            await errors.WriteLineAsync();
            await errors.WriteLineAsync("Stopped.");
            return Stopped;
        }
    }
}
