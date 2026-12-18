using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using WinAdm.Core.Abstractions;
using WinAdm.Core.Model;
using WinAdm.Core.Scheduling;
using WinAdm.Core.Scripts;

namespace WinAdm.Presentation.ViewModels.Automation;

/// <summary>One choice in the action list of the schedule dialog.</summary>
public sealed record ScheduledKindOption(ScheduledActionKind Kind, string Label)
{
    public override string ToString() => Label;
}

/// <summary>Creates schedule dialogs for the user card.</summary>
public sealed class ScheduleActionViewModelFactory(IScheduleStore store, OperationRunner runner, TimeProvider clock, IScriptStore? scripts = null, IScriptHost? scriptHost = null)
{
    public async Task<ScheduleActionViewModel> CreateAsync(UserDetails user, Session session, CancellationToken cancellationToken = default)
    {
        var available = scripts is null || scriptHost is null ? [] : await scripts.ListAsync(cancellationToken);
        return new ScheduleActionViewModel(user, session, store, runner, clock, available, canRunScripts: scriptHost is not null);
    }
}

/// <summary>
/// The "Schedule…" dialog on the user card: pick an action and a date, and it runs then.
/// The time is the admin's local time; it is stored in UTC.
/// </summary>
public sealed partial class ScheduleActionViewModel : ObservableObject
{
    private readonly UserDetails _user;
    private readonly Session _session;
    private readonly IScheduleStore _store;
    private readonly OperationRunner _runner;
    private readonly TimeProvider _clock;

    public ScheduleActionViewModel(
        UserDetails user,
        Session session,
        IScheduleStore store,
        OperationRunner runner,
        TimeProvider clock,
        IReadOnlyList<CustomScript> scripts,
        bool canRunScripts)
    {
        _user = user;
        _session = session;
        _store = store;
        _runner = runner;
        _clock = clock;

        var enabled = user.Summary.Enabled;
        Kinds.Add(new(enabled ? ScheduledActionKind.DisableAccount : ScheduledActionKind.EnableAccount, ScheduledAction.Describe(enabled ? ScheduledActionKind.DisableAccount : ScheduledActionKind.EnableAccount)));
        Kinds.Add(new(enabled ? ScheduledActionKind.EnableAccount : ScheduledActionKind.DisableAccount, ScheduledAction.Describe(enabled ? ScheduledActionKind.EnableAccount : ScheduledActionKind.DisableAccount)));
        foreach (var kind in new[] { ScheduledActionKind.RevokeSessions, ScheduledActionKind.RemoveLicenses, ScheduledActionKind.RemoveGroups })
        {
            Kinds.Add(new(kind, ScheduledAction.Describe(kind)));
        }

        if (canRunScripts && scripts.Count > 0)
        {
            Kinds.Add(new(ScheduledActionKind.RunScript, "Run a script"));
            foreach (var s in scripts)
            {
                Scripts.Add(s);
            }
        }

        SelectedKind = Kinds[0];
        SelectedScript = Scripts.FirstOrDefault();
        var tomorrow = clock.GetLocalNow().Date.AddDays(1);
        DueDate = tomorrow;
        Validate();
    }

    public string Title => $"Schedule an action for {_user.Summary.DisplayName}";

    public string UserPrincipalName => _user.Summary.UserPrincipalName;

    public ObservableCollection<ScheduledKindOption> Kinds { get; } = [];

    public ObservableCollection<CustomScript> Scripts { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsRunScript))]
    public partial ScheduledKindOption? SelectedKind { get; set; }

    public bool IsRunScript => SelectedKind?.Kind == ScheduledActionKind.RunScript;

    [ObservableProperty] public partial CustomScript? SelectedScript { get; set; }

    /// <summary>The local date. Bound to a date picker.</summary>
    [ObservableProperty] public partial DateTime? DueDate { get; set; }

    /// <summary>The local time of day as HH:mm.</summary>
    [ObservableProperty] public partial string DueTime { get; set; } = "08:00";

    [ObservableProperty] public partial string Note { get; set; } = string.Empty;

    public ObservableCollection<string> ValidationErrors { get; } = [];

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SaveCommand))]
    public partial bool IsSaving { get; private set; }

    [ObservableProperty] public partial bool IsSaved { get; private set; }

    [ObservableProperty] public partial string ResultText { get; private set; } = string.Empty;

    /// <summary>Raised after the action has been put on the schedule.</summary>
    public event EventHandler<ScheduledAction>? Saved;

    /// <summary>Sets the date to this many days from today, keeping the time.</summary>
    [RelayCommand]
    private void InDays(string? days)
    {
        if (int.TryParse(days, NumberStyles.Integer, CultureInfo.InvariantCulture, out var n))
        {
            DueDate = _clock.GetLocalNow().Date.AddDays(n);
        }
    }

    /// <summary>The due time in UTC, or null when the date or time is missing or not valid.</summary>
    public DateTimeOffset? DueAt
    {
        get
        {
            if (DueDate is not { } date || !TimeSpan.TryParseExact(DueTime.Trim(), ["h\\:mm", "hh\\:mm"], CultureInfo.InvariantCulture, out var time) || time >= TimeSpan.FromDays(1))
            {
                return null;
            }

            var local = DateTime.SpecifyKind(date.Date + time, DateTimeKind.Unspecified);
            var zone = _clock.LocalTimeZone;
            if (zone.IsInvalidTime(local))
            {
                local = local.AddHours(1);
            }

            return new DateTimeOffset(local, zone.GetUtcOffset(local)).ToUniversalTime();
        }
    }

    public ScheduledAction BuildAction() => new(
        Guid.NewGuid().ToString("N"),
        SelectedKind?.Kind ?? ScheduledActionKind.DisableAccount,
        _user.Summary.Id,
        _user.Summary.UserPrincipalName,
        _user.Summary.DisplayName,
        DueAt ?? DateTimeOffset.MinValue,
        _clock.GetUtcNow(),
        _session.AdminUpn,
        IsRunScript ? SelectedScript?.Id : null,
        IsRunScript ? SelectedScript?.Name : null,
        string.IsNullOrWhiteSpace(Note) ? null : Note.Trim());

    protected override void OnPropertyChanged(PropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);
        if (e.PropertyName is nameof(SelectedKind) or nameof(SelectedScript) or nameof(DueDate) or nameof(DueTime))
        {
            Validate();
        }
    }

    private void Validate()
    {
        var errors = new List<string>();
        if (DueAt is null)
        {
            errors.Add("Enter a date and a time as HH:mm, for example 08:00.");
        }
        else
        {
            errors.AddRange(BuildAction().Validate(_clock.GetUtcNow()));
        }

        if (!errors.SequenceEqual(ValidationErrors))
        {
            ValidationErrors.Clear();
            foreach (var error in errors)
            {
                ValidationErrors.Add(error);
            }
        }

        SaveCommand.NotifyCanExecuteChanged();
    }

    private bool CanSave() => !IsSaving && !IsSaved && ValidationErrors.Count == 0;

    [RelayCommand(CanExecute = nameof(CanSave))]
    private async Task SaveAsync(CancellationToken cancellationToken)
    {
        Validate();
        if (ValidationErrors.Count > 0)
        {
            return;
        }

        IsSaving = true;
        try
        {
            var operation = new ScheduleActionOperation(_store, BuildAction());
            var result = await _runner.RunAsync(operation, _session, cancellationToken);
            if (result.Succeeded)
            {
                IsSaved = true;
                ResultText = $"{operation.Action.Title} is scheduled for {ScheduleActionOperation.Format(operation.Action.DueAt)}. " +
                             "It runs when WinAdm is open and signed in to this tenant at that time, or at the next sign-in after it.";
                Saved?.Invoke(this, operation.Action);
            }
            else
            {
                ResultText = $"Could not schedule: {result.Error}";
            }
        }
        finally
        {
            IsSaving = false;
            SaveCommand.NotifyCanExecuteChanged();
        }
    }
}
