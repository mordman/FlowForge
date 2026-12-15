using System.Diagnostics;
using System.Diagnostics.Metrics;

namespace FlowForge.Sdk;

/// <summary>
/// Единая точка эмиссии телеметрии (§11.1, §11.4): в бизнес-коде блоков
/// инфраструктурного логирования нет — только этот класс.
/// Кардинальность: лейблы только из allow-list (block.type, workflow, outcome, reason).
/// </summary>
public static class Telemetry
{
    public const string ServiceName = "FlowForge.Blocks";

    public static readonly ActivitySource Blocks = new(ServiceName);

    private static readonly Meter Meter = new(ServiceName);

    public static readonly Histogram<double> BlockDuration =
        Meter.CreateHistogram<double>("flowforge.block.duration", "s");

    public static readonly Counter<long> BlockExecutions =
        Meter.CreateCounter<long>("flowforge.block.executions");

    public static readonly Counter<long> BlockErrors =
        Meter.CreateCounter<long>("flowforge.block.errors");

    public static readonly Counter<long> BlockRetries =
        Meter.CreateCounter<long>("flowforge.block.retries");

    public static readonly Counter<long> BlockTimeouts =
        Meter.CreateCounter<long>("flowforge.block.timeouts");

    public static readonly Counter<long> CheckpointsSaved =
        Meter.CreateCounter<long>("flowforge.checkpoints.saved");

    public static readonly Counter<long> RunsResumed =
        Meter.CreateCounter<long>("flowforge.runs.resumed");
}
