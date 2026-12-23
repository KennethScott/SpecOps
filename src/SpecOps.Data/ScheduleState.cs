namespace SpecOps.Data;

/// <summary>What happened last on a schedule. The schedule itself is part of the catalog (see CatalogVersion).</summary>
public sealed class ScheduleState
{
    public string ScheduleId { get; set; } = "";

    /// <summary>Everything due up to this time has been dealt with, so anything due after it was missed.</summary>
    public DateTime HandledUtc { get; set; }

    /// <summary>When it last ran, or tried to.</summary>
    public DateTime? LastRunUtc { get; set; }

    /// <summary>The last run; null if it couldn't start.</summary>
    public Guid? LastRunId { get; set; }

    /// <summary>The last run's SpecOps.Core.Execution.RunStatus name.</summary>
    public string? LastStatus { get; set; }

    /// <summary>Why it couldn't start, or was skipped.</summary>
    public string? LastProblem { get; set; }
}
