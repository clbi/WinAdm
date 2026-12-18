using WinAdm.Core.Abstractions;
using WinAdm.Core.Model;
using WinAdm.Core.Offboarding;
using WinAdm.Core.Operations;
using WinAdm.Core.Scripts;

namespace WinAdm.Core.Scheduling;

/// <summary>
/// Runs scheduled actions that have come due. Each one becomes an ordinary <see cref="IOperation"/> built from the
/// user's state at run time (not when it was scheduled), runs through <see cref="OperationRunner"/> so it is audited
/// as "Scheduled: …", and is then marked succeeded or failed in the store.
/// </summary>
public sealed class ScheduledActionRunner(
    IScheduleStore store,
    IDirectoryProvider directory,
    IDirectoryWriter writer,
    OperationRunner runner,
    TimeProvider clock,
    IScriptStore? scripts = null,
    IScriptHost? scriptHost = null)
{
    public const int MaxResultLength = 500;

    private readonly SemaphoreSlim _running = new(1, 1);

    public TimeProvider Clock => clock;

    /// <summary>Whether this runner can run scripts. Without a script host, scripts cannot be scheduled.</summary>
    public bool CanRunScripts => scripts is not null && scriptHost is not null;

    /// <summary>Runs every pending action whose time has come, oldest first, and returns them as finished.</summary>
    /// <remarks>If a run is already in progress (a timer tick during a long script), returns nothing instead of waiting.</remarks>
    public async Task<IReadOnlyList<ScheduledAction>> RunDueAsync(Session session, CancellationToken cancellationToken = default)
    {
        if (!await _running.WaitAsync(0, cancellationToken).ConfigureAwait(false))
        {
            return [];
        }

        try
        {
            var now = clock.GetUtcNow();
            var due = (await store.ListAsync(cancellationToken).ConfigureAwait(false)).Where(a => a.IsDue(now)).ToList();
            var finished = new List<ScheduledAction>();
            foreach (var action in due)
            {
                finished.Add(await RunOneAsync(action, session, cancellationToken).ConfigureAwait(false));
            }

            return finished;
        }
        finally
        {
            _running.Release();
        }
    }

    /// <summary>Runs one pending action now, whatever its due time, and returns it as finished.</summary>
    public async Task<ScheduledAction> RunNowAsync(ScheduledAction action, Session session, CancellationToken cancellationToken = default)
    {
        await _running.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var current = (await store.ListAsync(cancellationToken).ConfigureAwait(false)).FirstOrDefault(a => a.Id == action.Id) ?? action;
            return current.IsPending ? await RunOneAsync(current, session, cancellationToken).ConfigureAwait(false) : current;
        }
        finally
        {
            _running.Release();
        }
    }

    private async Task<ScheduledAction> RunOneAsync(ScheduledAction action, Session session, CancellationToken cancellationToken)
    {
        var (operation, describe) = await BuildAsync(action, cancellationToken).ConfigureAwait(false);
        var result = await runner.RunAsync(new NamedOperation(operation, $"Scheduled: {action.Title}"), session, cancellationToken).ConfigureAwait(false);

        var text = result.Succeeded
            ? describe?.Invoke() ?? (result.Applied.Count == 0 ? "Nothing to change" : $"{result.Applied.Count} change{(result.Applied.Count == 1 ? "" : "s")} made")
            : result.Error ?? "Failed";
        if (text.Length > MaxResultLength)
        {
            text = text[..MaxResultLength] + "…";
        }

        var finished = action with
        {
            Status = result.Succeeded ? ScheduledActionStatus.Succeeded : ScheduledActionStatus.Failed,
            CompletedAt = clock.GetUtcNow(),
            Result = text,
        };
        await store.SaveAsync(finished, cancellationToken).ConfigureAwait(false);
        return finished;
    }

    private async Task<(IOperation Operation, Func<string?>? Describe)> BuildAsync(ScheduledAction action, CancellationToken cancellationToken)
    {
        UserDetails? user;
        try
        {
            user = await directory.GetUserDetailsAsync(action.UserId, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return (new FailedOperation(action.UserPrincipalName, $"Could not read the user: {ex.Message}"), null);
        }

        if (user is null)
        {
            return (new FailedOperation(action.UserPrincipalName, $"{action.UserPrincipalName} no longer exists."), null);
        }

        switch (action.Kind)
        {
            case ScheduledActionKind.DisableAccount:
                return (new SetAccountEnabledAction(writer, user, enabled: false), null);
            case ScheduledActionKind.EnableAccount:
                return (new SetAccountEnabledAction(writer, user, enabled: true), null);
            case ScheduledActionKind.RevokeSessions:
                return (new RevokeSessionsAction(writer, user), null);
            case ScheduledActionKind.RemoveLicenses:
                return (OffboardingSubset(user, licenses: true), null);
            case ScheduledActionKind.RemoveGroups:
                return (OffboardingSubset(user, licenses: false), null);
            case ScheduledActionKind.RunScript:
                if (scripts is null || scriptHost is null)
                {
                    return (new FailedOperation(action.UserPrincipalName, "Scripts cannot run in this mode."), null);
                }

                var script = string.IsNullOrWhiteSpace(action.ScriptId) ? null : await scripts.GetAsync(action.ScriptId, cancellationToken).ConfigureAwait(false);
                if (script is null)
                {
                    return (new FailedOperation(action.UserPrincipalName, $"The script {action.ScriptName ?? action.ScriptId} has been deleted."), null);
                }

                var run = new RunScriptOperation(scriptHost, script, ScriptContext.For(user.Summary, ScriptTrigger.Scheduled));
                return (run, () => string.IsNullOrWhiteSpace(run.LastRun?.Output) ? "Script finished" : run.LastRun!.Output);
            default:
                return (new FailedOperation(action.UserPrincipalName, $"Unknown action {action.Kind}."), null);
        }
    }

    /// <summary>Reuses the offboarding planner for "remove all licenses" and "remove from all groups", so both behave the same way.</summary>
    private IOperation OffboardingSubset(UserDetails user, bool licenses)
    {
        var options = new OffboardingOptions
        {
            DisableAccount = false,
            RevokeSessions = false,
            ConvertMailboxToShared = false,
            RemoveGroups = !licenses,
            RemoveLicenses = licenses,
        };
        var plan = new OffboardingPlanner(writer).Plan(user, options);
        return plan.Steps.Count == 0 ? new NoChangeOperation() : plan.Steps[0];
    }

    private sealed class NamedOperation(IOperation inner, string name) : IOperation
    {
        public string Name => name;

        public Task<IReadOnlyList<PlannedChange>> PreviewAsync(CancellationToken cancellationToken = default) => inner.PreviewAsync(cancellationToken);

        public Task<OperationResult> ExecuteAsync(CancellationToken cancellationToken = default) => inner.ExecuteAsync(cancellationToken);
    }

    private sealed class FailedOperation(string target, string error) : IOperation
    {
        public string Name => target;

        public Task<IReadOnlyList<PlannedChange>> PreviewAsync(CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<PlannedChange>>([]);

        public Task<OperationResult> ExecuteAsync(CancellationToken cancellationToken = default) => Task.FromResult(OperationResult.Failure(error));
    }

    private sealed class NoChangeOperation : IOperation
    {
        public string Name => "No change";

        public Task<IReadOnlyList<PlannedChange>> PreviewAsync(CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<PlannedChange>>([]);

        public Task<OperationResult> ExecuteAsync(CancellationToken cancellationToken = default) => Task.FromResult(OperationResult.Success([]));
    }
}
