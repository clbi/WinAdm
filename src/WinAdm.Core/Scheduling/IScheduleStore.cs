namespace WinAdm.Core.Scheduling;

/// <summary>Where scheduled actions are kept. One store per tenant, on the admin's machine.</summary>
public interface IScheduleStore
{
    /// <summary>All actions, pending and finished, sorted by due time.</summary>
    Task<IReadOnlyList<ScheduledAction>> ListAsync(CancellationToken cancellationToken = default);

    /// <summary>Adds the action, or replaces the one with the same id.</summary>
    Task SaveAsync(ScheduledAction action, CancellationToken cancellationToken = default);
}
