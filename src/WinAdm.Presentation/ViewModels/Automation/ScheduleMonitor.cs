using WinAdm.Core.Abstractions;
using WinAdm.Core.Scheduling;

namespace WinAdm.Presentation.ViewModels.Automation;

/// <summary>
/// Runs due scheduled actions while the admin is signed in: once at sign-in (to catch up on anything that came due
/// while WinAdm was closed) and then every <see cref="Interval"/>. Start it on the UI thread; <see cref="Ran"/> is raised there.
/// </summary>
public sealed class ScheduleMonitor(ScheduledActionRunner runner, TimeSpan? interval = null) : IDisposable
{
    private CancellationTokenSource? _cts;

    public TimeSpan Interval { get; } = interval ?? TimeSpan.FromMinutes(1);

    /// <summary>Raised after a check that ran at least one action.</summary>
    public event EventHandler<IReadOnlyList<ScheduledAction>>? Ran;

    /// <summary>Raised when a check could not run, for example because the schedule file is damaged.</summary>
    public event EventHandler<string>? Failed;

    public bool IsRunning => _cts is not null;

    /// <summary>Starts checking for <paramref name="session"/>, or stops when it is null.</summary>
    public void Attach(Session? session)
    {
        _cts?.Cancel();
        _cts?.Dispose();
        _cts = null;
        if (session is null)
        {
            return;
        }

        _cts = new CancellationTokenSource();
        _ = LoopAsync(session, _cts.Token);
    }

    /// <summary>Checks once now. Returns what ran.</summary>
    public async Task<IReadOnlyList<ScheduledAction>> CheckAsync(Session session, CancellationToken cancellationToken = default)
    {
        IReadOnlyList<ScheduledAction> finished;
        try
        {
            finished = await runner.RunDueAsync(session, cancellationToken);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            Failed?.Invoke(this, ex.Message);
            return [];
        }

        if (finished.Count > 0)
        {
            Ran?.Invoke(this, finished);
        }

        return finished;
    }

    private async Task LoopAsync(Session session, CancellationToken cancellationToken)
    {
        try
        {
            await CheckAsync(session, cancellationToken);
            using var timer = new PeriodicTimer(Interval);
            while (await timer.WaitForNextTickAsync(cancellationToken))
            {
                await CheckAsync(session, cancellationToken);
            }
        }
        catch (OperationCanceledException)
        {
        }
    }

    public void Dispose() => Attach(null);
}
