using Docker.DotNet;
using Docker.DotNet.Models;
using Microsoft.Extensions.Logging;

namespace Autobots.Supervisor;

/// <summary>
/// The egress setting of the computers, as a simplified port of the TypeScript egress module.
/// <c>open</c> does nothing. <c>restricted</c> and <c>auto</c> probe the computer image: a
/// container runs a command that tries to reach the internet. When the probe shows the host
/// firewall rules are not in place, <c>restricted</c> refuses computer creates and <c>auto</c>
/// warns and continues, as the TypeScript supervisor does.
/// </summary>
public sealed class EgressProbe(ComputerStore store, SupervisorOptions options, ILogger<EgressProbe> logger)
{
    private const string ProbeScript = "curl -m 5 -sS -o /dev/null https://example.com && echo reachable || echo blocked";

    /// <summary><c>open</c> until a successful probe says the rules are in place.</summary>
    public string Mode { get; private set; } = "open";

    private bool _probed;

    /// <summary>Runs the probe once at startup when the setting needs it. Open egress needs no probe.</summary>
    public async Task EnsureAsync(CancellationToken cancellationToken)
    {
        switch (options.Egress)
        {
            case "open":
                // Open egress does not verify the firewall rules, so there is nothing to probe.
                break;
            case "restricted":
            case "auto":
                await ProbeAsync(cancellationToken);
                break;
            default:
                logger.LogWarning("The egress setting {Setting} is not known. Computers stay open.", options.Egress);
                break;
        }
    }

    /// <summary>True when a computer create must go through: <c>restricted</c> refuses until the probe verifies the rules.</summary>
    public bool AllowsCreate => options.Egress != "restricted" || Mode == "restricted";

    public string Report() => options.Egress switch
    {
        "open" => "Open egress. Computers may reach the host, LAN and cloud metadata.",
        "restricted" when Mode == "restricted" => "Restricted egress. The supervisor verified the host firewall rules.",
        "restricted" => "Computer starts are blocked because the host firewall rules could not be verified.",
        "auto" when Mode == "restricted" => "Restricted egress. The supervisor verified the host firewall rules.",
        "auto" => "Open egress fallback. Computers may reach the host, LAN and cloud metadata.",
        _ => $"The egress setting {options.Egress} is not known.",
    };

    private async Task ProbeAsync(CancellationToken cancellationToken)
    {
        if (_probed)
        {
            return;
        }

        _probed = true;
        try
        {
            await store.EnsureImageAsync(options.DefaultImage, cancellationToken);
            var created = await store.Docker.Containers.CreateContainerAsync(new CreateContainerParameters
            {
                Image = options.DefaultImage,
                Cmd = ["sh", "-c", ProbeScript],
                HostConfig = new HostConfig { AutoRemove = true },
            }, cancellationToken);

            await store.Docker.Containers.StartContainerAsync(created.ID, new ContainerStartParameters(), cancellationToken);
            var wait = await store.Docker.Containers.WaitContainerAsync(created.ID, cancellationToken);
            var logs = await store.Docker.Containers.GetContainerLogsAsync(created.ID, false,
                new ContainerLogsParameters { ShowStdout = true, ShowStderr = false }, cancellationToken);
            var (stdout, _) = await logs.ReadOutputToEndAsync(cancellationToken);
            var output = stdout;

            if (wait.StatusCode == 0 && output.Contains("reachable", StringComparison.Ordinal))
            {
                if (options.Egress == "restricted")
                {
                    // A probe that could not finish decides nothing; a reachable answer decides.
                    Mode = "open";
                    logger.LogError("Computer egress is set to restricted, but a computer can reach the internet. The host firewall rules are missing.");
                }
                else
                {
                    logger.LogWarning("Computer egress is open: the host firewall rules are not installed.");
                }
            }
            else if (wait.StatusCode == 0)
            {
                Mode = "restricted";
                logger.LogInformation("Restricted computer egress verified.");
            }
            else
            {
                logger.LogWarning("The egress probe did not finish. Computers keep their current mode.");
            }
        }
        catch (Exception exception) when (exception is DockerApiException or HttpRequestException or IOException or OperationCanceledException)
        {
            logger.LogWarning(exception, "The egress probe failed. Computers keep their current mode.");
        }
    }
}
