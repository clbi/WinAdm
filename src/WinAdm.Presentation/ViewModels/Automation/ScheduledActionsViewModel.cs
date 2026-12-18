using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using WinAdm.Core.Abstractions;
using WinAdm.Core.Scheduling;
using WinAdm.Presentation.Dialogs;

namespace WinAdm.Presentation.ViewModels.Automation;

/// <summary>One row of the scheduled actions list.</summary>
public sealed class ScheduledActionItem(ScheduledAction action, DateTimeOffset now)
{
    public ScheduledAction Action { get; } = action;

    public string Title => Action.Title;

    public string User => $"{Action.UserDisplayName} ({Action.UserPrincipalName})";

    public string DueText => ScheduleActionOperation.Format(Action.DueAt);

    public bool IsPending => Action.IsPending;

    public bool IsOverdue => Action.IsDue(now);

    public string StatusText => Action.Status switch
    {
        ScheduledActionStatus.Pending when IsOverdue => "Due now",
        ScheduledActionStatus.Pending => "Scheduled",
        ScheduledActionStatus.Succeeded => "Done",
        ScheduledActionStatus.Failed => "Failed",
        ScheduledActionStatus.Cancelled => "Cancelled",
        _ => Action.Status.ToString(),
    };

    public string Details
    {
        get
        {
            var parts = new List<string> { $"Scheduled by {Action.CreatedBy} on {ScheduleActionOperation.Format(Action.CreatedAt)}" };
            if (Action.CompletedAt is { } completed && Action.Status != ScheduledActionStatus.Cancelled)
            {
                parts.Add($"ran {ScheduleActionOperation.Format(completed)}");
            }

            if (!string.IsNullOrWhiteSpace(Action.Note))
            {
                parts.Add(Action.Note!);
            }

            return string.Join(" · ", parts);
        }
    }

    public string? Result => Action.Result;
}

/// <summary>The "Scheduled" window: every scheduled action for this tenant, with cancel and run-now.</summary>
public sealed partial class ScheduledActionsViewModel(
    IScheduleStore store,
    ScheduledActionRunner scheduler,
    OperationRunner runner,
    IOperationDialogs dialogs) : ObservableObject
{
    private IReadOnlyList<ScheduledAction> _all = [];

    public ObservableCollection<ScheduledActionItem> Items { get; } = [];

    /// <summary>Set by the main window when the admin signs in or out. Run and cancel need a session.</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(CancelCommand), nameof(RunNowCommand))]
    public partial Session? Session { get; set; }

    [ObservableProperty] public partial bool ShowFinished { get; set; }

    [ObservableProperty] public partial string StatusText { get; private set; } = string.Empty;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(CancelCommand), nameof(RunNowCommand))]
    public partial bool IsBusy { get; private set; }

    /// <summary>Called after an action ran, so the main window can reload the user it changed.</summary>
    public Func<string, Task>? Changed { get; set; }

    partial void OnShowFinishedChanged(bool value) => Fill();

    [RelayCommand]
    public async Task LoadAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            _all = await store.ListAsync(cancellationToken);
            Fill();
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            StatusText = $"Could not load the schedule: {ex.Message}";
        }
    }

    private void Fill()
    {
        var now = scheduler.Clock.GetUtcNow();
        Items.Clear();
        var shown = ShowFinished ? _all.OrderByDescending(a => a.DueAt) : _all.Where(a => a.IsPending).OrderBy(a => a.DueAt);
        foreach (var action in shown)
        {
            Items.Add(new ScheduledActionItem(action, now));
        }

        var pending = _all.Count(a => a.IsPending);
        StatusText = pending == 0 ? "Nothing is scheduled." : $"{pending} pending";
    }

    private bool CanAct(ScheduledActionItem? item) => item is { IsPending: true } && Session is not null && !IsBusy;

    [RelayCommand(CanExecute = nameof(CanAct))]
    private async Task CancelAsync(ScheduledActionItem? item)
    {
        if (item is null || Session is null)
        {
            return;
        }

        var operation = new CancelScheduledActionOperation(store, item.Action, scheduler.Clock);
        if (!await dialogs.ConfirmAsync($"Cancel: {item.Title}", await operation.PreviewAsync()))
        {
            return;
        }

        IsBusy = true;
        try
        {
            var result = await runner.RunAsync(operation, Session);
            StatusText = result.Succeeded ? $"Cancelled \"{item.Title}\" for {item.Action.UserDisplayName}." : $"Not cancelled: {result.Error}";
            await LoadAsync();
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand(CanExecute = nameof(CanAct))]
    private async Task RunNowAsync(ScheduledActionItem? item)
    {
        if (item is null || Session is null)
        {
            return;
        }

        IsBusy = true;
        try
        {
            var finished = await scheduler.RunNowAsync(item.Action, Session);
            StatusText = $"{finished.Title} for {finished.UserDisplayName}: {finished.Result}";
            await LoadAsync();
            if (Changed is not null && finished.Status == ScheduledActionStatus.Succeeded)
            {
                await Changed(finished.UserId);
            }
        }
        finally
        {
            IsBusy = false;
        }
    }
}
