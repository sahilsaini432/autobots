namespace Autobots.Supervisor;

/// <summary>
/// The settings of the supervisor. They come from the environment, as the TypeScript supervisor
/// reads them, or from the <c>Supervisor</c> configuration section.
/// </summary>
public sealed class SupervisorOptions
{
    /// <summary>The bearer token that every request must carry. Empty refuses every request.</summary>
    public string Token { get; set; } = "";

    /// <summary>The address the supervisor binds.</summary>
    public string Host { get; set; } = "127.0.0.1";

    /// <summary>The port the supervisor binds.</summary>
    public int Port { get; set; } = 7091;

    /// <summary>The image of a computer. The AppHost gives the computer image it builds.</summary>
    public string Image { get; set; } = "debian:bookworm-slim";

    /// <summary>
    /// Where the workspace volume is mounted. Commands start here. It is the home of the computer
    /// image, so a new volume takes the write access of that home. A folder the image does not have,
    /// such as /workspace, is made root-owned when Docker creates the mount point, and the computer
    /// could not write to it.
    /// </summary>
    public string WorkspacePath { get; set; } = "/home/autobots";

    /// <summary>The memory limit of a computer.</summary>
    public long MemoryBytes { get; set; } = 1L << 30;

    /// <summary>The CPU limit of a computer, as a share of one CPU.</summary>
    public double Cpus { get; set; } = 1;

    /// <summary>The process limit of a computer.</summary>
    public long PidsLimit { get; set; } = 512;

    /// <summary>The OTLP endpoint that computers send their telemetry to. Empty means no telemetry.</summary>
    public string? OtlpEndpoint { get; set; }

    /// <summary><c>grpc</c> or <c>http/protobuf</c>. Empty keeps the default of the exporter.</summary>
    public string? OtlpProtocol { get; set; }

    /// <summary>The headers for the OTLP endpoint, as <c>name=value,name=value</c>.</summary>
    public string? OtlpHeaders { get; set; }

    /// <summary><c>open</c>, <c>restricted</c> or <c>auto</c>. See <see cref="EgressProbe"/>.</summary>
    public string Egress { get; set; } = "open";

    /// <summary>The most active screens of a team computer. Zero means no limit.</summary>
    public int TeamScreenLimit { get; set; }

    /// <summary>
    /// A Docker network for the computers, or null. When the supervisor runs in a container, the computers join the
    /// network of the other services, and the screen address is the computer name on that network. When it is null,
    /// Docker publishes the screen port on the host loopback.
    /// </summary>
    public string? Network { get; set; }

    /// <summary>Reads the settings from configuration. Environment names keep the TypeScript ones.</summary>
    public static SupervisorOptions From(IConfiguration configuration) => new()
    {
        Token = First(configuration, "SANDBOX_SUPERVISOR_TOKEN", "Supervisor:Token") ?? "",
        Host = First(configuration, "SUPERVISOR_HOST", "Supervisor:Host") ?? "127.0.0.1",
        Port = int.TryParse(First(configuration, "SUPERVISOR_PORT", "Supervisor:Port"), out var port) ? port : 7091,
        Image = First(configuration, "Sandbox:Image", "AUTOBOTS_COMPUTER_IMAGE") ?? "debian:bookworm-slim",
        WorkspacePath = First(configuration, "Sandbox:WorkspacePath") ?? "/home/autobots",
        MemoryBytes = ParseSize(First(configuration, "AUTOBOTS_COMPUTER_MEMORY", "Sandbox:MemoryBytes")) ?? 1L << 30,
        Cpus = double.TryParse(First(configuration, "AUTOBOTS_COMPUTER_CPUS", "Sandbox:Cpus"), System.Globalization.CultureInfo.InvariantCulture, out var cpus) ? cpus : 1,
        PidsLimit = long.TryParse(First(configuration, "AUTOBOTS_COMPUTER_PIDS_LIMIT", "Sandbox:PidsLimit"), out var pids) ? pids : 512,
        OtlpEndpoint = NullIfEmpty(configuration["SANDBOX_OTLP_ENDPOINT"]),
        OtlpProtocol = NullIfEmpty(configuration["SANDBOX_OTLP_PROTOCOL"]),
        OtlpHeaders = NullIfEmpty(configuration["SANDBOX_OTLP_HEADERS"]),
        Egress = First(configuration, "SANDBOX_COMPUTER_EGRESS", "Sandbox:Egress") ?? "open",
        TeamScreenLimit = int.TryParse(First(configuration, "SANDBOX_TEAM_SCREEN_LIMIT", "Sandbox:TeamScreenLimit"), out var limit) ? limit : 0,
        Network = NullIfEmpty(configuration["Sandbox:Network"]),
    };

    /// <summary>Parses a size like <c>2g</c>, <c>512m</c> or plain bytes. Null when the value does not parse.</summary>
    public static long? ParseSize(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        value = value.Trim();
        var number = value;
        var multiplier = 1L;
        switch (value[^1])
        {
            case 'g' or 'G': multiplier = 1L << 30; number = value[..^1]; break;
            case 'm' or 'M': multiplier = 1L << 20; number = value[..^1]; break;
            case 'k' or 'K': multiplier = 1L << 10; number = value[..^1]; break;
        }

        return long.TryParse(number, out var amount) ? amount * multiplier : null;
    }

    private static string? First(IConfiguration configuration, params string[] names) =>
        names.Select(n => configuration[n]).FirstOrDefault(v => !string.IsNullOrWhiteSpace(v));

    private static string? NullIfEmpty(string? value) => string.IsNullOrWhiteSpace(value) ? null : value;
}
