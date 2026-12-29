namespace Autobots.Agent;

/// <summary>The timing of a run. The defaults suit production. Tests use shorter values.</summary>
public sealed class RunOptions
{
    /// <summary>How long a lease lasts without a heartbeat. A dead holder loses its run after this time.</summary>
    public TimeSpan LeaseTtl { get; set; } = TimeSpan.FromSeconds(30);

    /// <summary>How often the holder renews its lease and checks if the run was stopped.</summary>
    public TimeSpan HeartbeatInterval { get; set; } = TimeSpan.FromSeconds(10);

    /// <summary>The shortest time between two writes of the partial reply. Zero writes at each update.</summary>
    public TimeSpan FlushInterval { get; set; } = TimeSpan.FromMilliseconds(250);

    /// <summary>The longest time that one attempt can last before the backup job starts the run again.</summary>
    public TimeSpan AttemptTimeout { get; set; } = TimeSpan.FromMinutes(10);

    /// <summary>Extra time after <see cref="AttemptTimeout"/> before the backup job is due.</summary>
    public TimeSpan JobMargin { get; set; } = TimeSpan.FromSeconds(30);

    /// <summary>How often a worker looks for due backup jobs and runs without a live holder.</summary>
    public TimeSpan SweepInterval { get; set; } = TimeSpan.FromSeconds(5);

    /// <summary>A run that fails this many times in a row ends as failed.</summary>
    public int MaxAttempts { get; set; } = 3;

    /// <summary>The longest time that one tool call can take.</summary>
    public TimeSpan ToolTimeout { get; set; } = TimeSpan.FromSeconds(60);

    /// <summary>The most bot replies in a group chat after one message from a person.</summary>
    public int MaxGroupReplies { get; set; } = 100;

    /// <summary>The most turns of the nested computer-mode loop for one call. This stops a screen task that does not end.</summary>
    public int MaxToolRounds { get; set; } = 25;

    public TimeSpan JobDelay => AttemptTimeout + JobMargin;
}
