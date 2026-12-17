using WinAdm.Core.Abstractions;

namespace WinAdm.Core.Offboarding;

public enum StepStatus
{
    Pending,
    Running,
    Succeeded,
    Failed,

    /// <summary>Not run because an earlier step that must succeed failed.</summary>
    NotRun,
}

public sealed record StepOutcome(OffboardingStep Step, StepStatus Status, IReadOnlyList<PlannedChange> Applied, string? Error = null);

/// <summary>
/// Runs a reviewed <see cref="OffboardingPlan"/> step by step through <see cref="OperationRunner"/>, so every step gets
/// its own audit entry. A failed step does not stop the rest, except one marked <see cref="OffboardingStep.StopOnFailure"/>.
/// </summary>
public sealed class OffboardingExecutor(OperationRunner runner)
{
    /// <param name="onProgress">Called on the caller's context each time a step starts or ends, with its index in the plan.</param>
    public async Task<IReadOnlyList<StepOutcome>> RunAsync(
        OffboardingPlan plan,
        Session session,
        Action<int, StepOutcome>? onProgress = null,
        CancellationToken cancellationToken = default)
    {
        var outcomes = plan.Steps.Select(s => new StepOutcome(s, StepStatus.Pending, [])).ToList();
        var stopped = false;

        for (var i = 0; i < plan.Steps.Count; i++)
        {
            var step = plan.Steps[i];
            if (stopped)
            {
                Report(i, outcomes[i] with { Status = StepStatus.NotRun });
                continue;
            }

            Report(i, outcomes[i] with { Status = StepStatus.Running });
            var result = await runner.RunAsync(step, session, cancellationToken);
            Report(i, new StepOutcome(step, result.Succeeded ? StepStatus.Succeeded : StepStatus.Failed, result.Applied, result.Error));

            if (!result.Succeeded && step.StopOnFailure)
            {
                stopped = true;
            }
        }

        return outcomes;

        void Report(int index, StepOutcome outcome)
        {
            outcomes[index] = outcome;
            onProgress?.Invoke(index, outcome);
        }
    }
}
