using System.Globalization;
using WinAdm.Core.Abstractions;

namespace WinAdm.Core.Scheduling;

/// <summary>Puts an action on the schedule. Run through <see cref="OperationRunner"/> so the change log shows who scheduled what.</summary>
public sealed class ScheduleActionOperation(IScheduleStore store, ScheduledAction action) : IOperation
{
    public ScheduledAction Action { get; } = action;

    public string Name => $"Schedule: {Action.Title}";

    public PlannedChange Change => new(Action.UserPrincipalName, "Scheduled action", null, $"{Action.Title} at {Format(Action.DueAt)}");

    public Task<IReadOnlyList<PlannedChange>> PreviewAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<PlannedChange>>([Change]);

    public async Task<OperationResult> ExecuteAsync(CancellationToken cancellationToken = default)
    {
        await store.SaveAsync(Action, cancellationToken).ConfigureAwait(false);
        return OperationResult.Success([Change]);
    }

    /// <summary>A due time as the admin's local time, the way the change log and lists show it.</summary>
    public static string Format(DateTimeOffset time) => time.ToLocalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);
}

/// <summary>Takes a pending action off the schedule. It stays in the file as cancelled.</summary>
public sealed class CancelScheduledActionOperation(IScheduleStore store, ScheduledAction action, TimeProvider clock) : IOperation
{
    public string Name => $"Cancel scheduled: {action.Title}";

    private PlannedChange Change => new(action.UserPrincipalName, "Scheduled action", $"{action.Title} at {ScheduleActionOperation.Format(action.DueAt)}", null);

    public Task<IReadOnlyList<PlannedChange>> PreviewAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<PlannedChange>>(action.IsPending ? [Change] : []);

    public async Task<OperationResult> ExecuteAsync(CancellationToken cancellationToken = default)
    {
        var current = (await store.ListAsync(cancellationToken).ConfigureAwait(false)).FirstOrDefault(a => a.Id == action.Id);
        if (current is not { IsPending: true })
        {
            return OperationResult.Failure("The action is no longer pending. It may have run already.");
        }

        await store.SaveAsync(current with { Status = ScheduledActionStatus.Cancelled, CompletedAt = clock.GetUtcNow(), Result = "Cancelled" }, cancellationToken).ConfigureAwait(false);
        return OperationResult.Success([Change]);
    }
}
