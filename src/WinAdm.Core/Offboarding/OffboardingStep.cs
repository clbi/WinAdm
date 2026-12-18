using WinAdm.Core.Abstractions;

namespace WinAdm.Core.Offboarding;

public enum OffboardingStepKind
{
    DisableAccount,
    RevokeSessions,
    ConvertMailboxToShared,
    GrantMailboxAccess,
    SetAutoReply,
    RemoveGroups,
    RemoveLicenses,
    MoveToLeaversOu,
    RunScript,
}

/// <summary>One change inside a step, with the writer call that makes it.</summary>
internal sealed record StepAction(PlannedChange Change, Func<CancellationToken, Task> Apply);

/// <summary>
/// One line of the offboarding checklist. It is an <see cref="IOperation"/>, so the runner audits each step on its own
/// and the log shows exactly which parts of an offboarding went through.
/// </summary>
public sealed class OffboardingStep : IOperation
{
    private readonly IReadOnlyList<StepAction> _actions;

    internal OffboardingStep(OffboardingStepKind kind, string title, string userPrincipalName, IReadOnlyList<StepAction> actions, bool stopOnFailure = false, string? warning = null)
    {
        Kind = kind;
        Title = title;
        UserPrincipalName = userPrincipalName;
        _actions = actions;
        StopOnFailure = stopOnFailure;
        Warning = warning;
    }

    public OffboardingStepKind Kind { get; }

    public string Title { get; }

    public string UserPrincipalName { get; }

    /// <summary>When true and the step fails, the steps after it do not run.</summary>
    public bool StopOnFailure { get; }

    /// <summary>Something the admin should know before running this step.</summary>
    public string? Warning { get; }

    public IReadOnlyList<PlannedChange> Changes => _actions.Select(a => a.Change).ToList();

    public string Name => $"Offboarding: {Title}";

    public Task<IReadOnlyList<PlannedChange>> PreviewAsync(CancellationToken cancellationToken = default) => Task.FromResult(Changes);

    /// <summary>Applies the changes in order and stops at the first one that throws, reporting what was already applied.</summary>
    public async Task<OperationResult> ExecuteAsync(CancellationToken cancellationToken = default)
    {
        var applied = new List<PlannedChange>();
        foreach (var action in _actions)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                await action.Apply(cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                return OperationResult.Failure($"{action.Change.What} ({action.Change.Before ?? action.Change.After}): {ex.Message}", applied);
            }

            applied.Add(action.Change);
        }

        return OperationResult.Success(applied);
    }
}

/// <summary>A step that was left out of the plan, and why.</summary>
public sealed record SkippedStep(OffboardingStepKind Kind, string Title, string Reason);

/// <summary>The reviewed checklist: what will run, in order, and what was left out.</summary>
public sealed record OffboardingPlan(
    string UserId,
    string UserPrincipalName,
    string DisplayName,
    IReadOnlyList<OffboardingStep> Steps,
    IReadOnlyList<SkippedStep> Skipped)
{
    public int ChangeCount => Steps.Sum(s => s.Changes.Count);
}
