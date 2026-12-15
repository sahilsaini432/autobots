using System.Diagnostics;

namespace Autobots.Supervisor;

/// <summary>
/// The trace source of the supervisor. The service defaults register it for export, so a span
/// here continues the trace of the api call that asked for the work.
/// </summary>
public static class SupervisorTelemetry
{
    public const string SourceName = "Autobots.Supervisor";

    public static readonly ActivitySource Source = new(SourceName);
}
