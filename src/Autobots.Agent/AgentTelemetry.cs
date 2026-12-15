using System.Diagnostics;

namespace Autobots.Agent;

/// <summary>The trace source of runs and tool calls. The service defaults register it for export.</summary>
public static class AgentTelemetry
{
    public const string SourceName = "Autobots.Agent";

    public static readonly ActivitySource Source = new(SourceName);
}
