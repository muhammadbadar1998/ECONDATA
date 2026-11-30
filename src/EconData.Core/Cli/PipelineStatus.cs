namespace EconData.Core.Cli;

/// <summary>Overall outcome of a pipeline run.</summary>
public enum PipelineRunStatus
{
    Success,
    Partial,
    Failed,
}

/// <summary>
/// Single definition of SUCCESS/PARTIAL/FAILED for a <see cref="PipelineSummary"/>, including
/// the zero-metric case (no work attempted = failed).
/// </summary>
public static class PipelineStatus
{
    public static PipelineRunStatus Evaluate(PipelineSummary summary)
    {
        ArgumentNullException.ThrowIfNull(summary);
        if (summary.Outcomes.Count == 0)
        {
            return PipelineRunStatus.Success;
        }

        var succeeded = summary.Outcomes.Any(outcome => outcome.Outcome is PipelineOutcome.Succeeded or PipelineOutcome.PartiallySucceeded);
        var failed = summary.FailedMetrics.Count;
        if (!succeeded)
        {
            return PipelineRunStatus.Failed;
        }

        return failed == 0 ? PipelineRunStatus.Success : PipelineRunStatus.Partial;
    }

    public static string ToWire(PipelineRunStatus status) => status switch
    {
        PipelineRunStatus.Success => "SUCCESS",
        PipelineRunStatus.Partial => "PARTIAL",
        _ => "FAILED",
    };
}
