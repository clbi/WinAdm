using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using WinAdm.Core.Abstractions;
using WinAdm.Core.Model;
using WinAdm.Core.Offboarding;
using WinAdm.Core.Scheduling;
using WinAdm.Core.Scripts;

namespace WinAdm.Presentation.ViewModels;

public enum OffboardingStage
{
    /// <summary>The admin picks which steps to run.</summary>
    Configure,

    /// <summary>Every change is listed; nothing has run yet.</summary>
    Review,

    Running,

    Done,
}

/// <summary>Creates offboarding wizards for the user card. Settings such as the leavers OU come from here.</summary>
/// <remarks>The script and schedule services are optional: without them the wizard offers no scripts and cannot delay license removal.</remarks>
public sealed class OffboardingViewModelFactory(
    IDirectoryWriter writer,
    OperationRunner runner,
    OffboardingDefaults defaults,
    IScriptStore? scripts = null,
    IScriptHost? scriptHost = null,
    IScheduleStore? schedule = null,
    TimeProvider? clock = null)
{
    public OffboardingViewModel Create(UserDetails user, Session session) => Create(user, session, []);

    /// <summary>Creates the wizard with the script library loaded.</summary>
    public async Task<OffboardingViewModel> CreateAsync(UserDetails user, Session session, CancellationToken cancellationToken = default)
    {
        var available = scripts is null || scriptHost is null ? [] : await scripts.ListAsync(cancellationToken);
        return Create(user, session, available);
    }

    private OffboardingViewModel Create(UserDetails user, Session session, IReadOnlyList<CustomScript> available) =>
        new(user, session, new OffboardingPlanner(writer, scriptHost), new OffboardingExecutor(runner), defaults,
            new OffboardingAutomation(available, schedule, runner, clock ?? TimeProvider.System));
}

/// <summary>Scripts the admin can add as steps, and where a delayed license removal is scheduled.</summary>
public sealed record OffboardingAutomation(IReadOnlyList<CustomScript> Scripts, IScheduleStore? Schedule, OperationRunner? Runner, TimeProvider Clock)
{
    public static OffboardingAutomation None { get; } = new([], null, null, TimeProvider.System);
}

/// <summary>Per-tenant defaults for the wizard. Later read from settings; demo mode passes the demo forest's OU.</summary>
public sealed record OffboardingDefaults(string? LeaversOu);

/// <summary>Guided offboarding: configure, review every change, then run and watch each step.</summary>
public sealed partial class OffboardingViewModel : ObservableObject
{
    private readonly UserDetails _user;
    private readonly Session _session;
    private readonly OffboardingPlanner _planner;
    private readonly OffboardingExecutor _executor;
    private readonly OffboardingAutomation _automation;
    private OffboardingPlan? _plan;

    public OffboardingViewModel(UserDetails user, Session session, OffboardingPlanner planner, OffboardingExecutor executor, OffboardingDefaults defaults, OffboardingAutomation? automation = null)
    {
        _automation = automation ?? OffboardingAutomation.None;
        foreach (var script in _automation.Scripts)
        {
            var item = new Onboarding.SelectableItem(script.Id, script.Name, script.Description);
            item.PropertyChanged += (_, _) => Validate();
            Scripts.Add(item);
        }

        CanDelayLicenseRemoval = _automation.Schedule is not null && _automation.Runner is not null && user.Licenses.Count > 0;
        _user = user;
        _session = session;
        _planner = planner;
        _executor = executor;

        HasMailbox = user.Mailbox is not null;
        HasAdAccount = user.Summary.Source.HasFlag(DirectorySource.ActiveDirectory) && user.DistinguishedName is not null;
        LeaversOu = defaults.LeaversOu ?? string.Empty;
        MoveToLeaversOu = HasAdAccount && !string.IsNullOrWhiteSpace(defaults.LeaversOu);
        SetAutoReply = HasMailbox;
        AutoReplyMessage = OffboardingOptions.DefaultAutoReplyWithoutDelegate;
        GrantMailboxAccess = HasMailbox;
        Validate();
    }

    public string DisplayName => _user.Summary.DisplayName;

    public string UserPrincipalName => _user.Summary.UserPrincipalName;

    public string Title => $"Offboard {DisplayName}";

    public bool HasMailbox { get; }

    public bool HasAdAccount { get; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsConfiguring), nameof(IsReviewing), nameof(IsRunningOrDone), nameof(IsDone))]
    [NotifyCanExecuteChangedFor(nameof(ReviewCommand), nameof(BackCommand), nameof(RunCommand))]
    public partial OffboardingStage Stage { get; private set; } = OffboardingStage.Configure;

    public bool IsConfiguring => Stage == OffboardingStage.Configure;

    public bool IsReviewing => Stage == OffboardingStage.Review;

    public bool IsRunningOrDone => Stage is OffboardingStage.Running or OffboardingStage.Done;

    public bool IsDone => Stage == OffboardingStage.Done;

    // Configure page

    [ObservableProperty]
    public partial bool DisableAccount { get; set; } = true;

    [ObservableProperty]
    public partial bool RevokeSessions { get; set; } = true;

    [ObservableProperty]
    public partial bool ConvertMailboxToShared { get; set; } = true;

    [ObservableProperty]
    public partial bool GrantMailboxAccess { get; set; }

    [ObservableProperty]
    public partial string MailboxDelegateUpn { get; set; } = string.Empty;

    [ObservableProperty]
    public partial bool SetAutoReply { get; set; }

    [ObservableProperty]
    public partial string AutoReplyMessage { get; set; } = string.Empty;

    [ObservableProperty]
    public partial bool RemoveGroups { get; set; } = true;

    [ObservableProperty]
    public partial bool RemoveLicenses { get; set; } = true;

    [ObservableProperty]
    public partial bool MoveToLeaversOu { get; set; }

    /// <summary>Custom scripts the admin can tick to run as the last steps.</summary>
    public ObservableCollection<Onboarding.SelectableItem> Scripts { get; } = [];

    public bool HasScripts => Scripts.Count > 0;

    /// <summary>True when licenses can be removed later by a scheduled action instead of now.</summary>
    public bool CanDelayLicenseRemoval { get; }

    /// <summary>Keep the licenses for now and schedule their removal <see cref="LicenseRemovalDelayDays"/> days after the run.</summary>
    [ObservableProperty]
    public partial bool DelayLicenseRemoval { get; set; }

    [ObservableProperty]
    public partial int LicenseRemovalDelayDays { get; set; } = 30;

    [ObservableProperty]
    public partial string LeaversOu { get; set; } = string.Empty;

    public ObservableCollection<string> ValidationErrors { get; } = [];

    // Review and run pages

    public ObservableCollection<OffboardingStepViewModel> Steps { get; } = [];

    public ObservableCollection<string> SkippedSteps { get; } = [];

    [ObservableProperty]
    public partial string ReviewSummary { get; private set; } = string.Empty;

    /// <summary>The admin ticks this after reading the review. Run stays disabled until then.</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(RunCommand))]
    public partial bool Confirmed { get; set; }

    [ObservableProperty]
    public partial string ResultSummary { get; private set; } = string.Empty;

    /// <summary>True when the run finished and every step succeeded.</summary>
    [ObservableProperty]
    public partial bool Succeeded { get; private set; }

    /// <summary>Raised when the run has finished, so the user card can be reloaded.</summary>
    public event EventHandler? Completed;

    public OffboardingOptions BuildOptions() => new()
    {
        DisableAccount = DisableAccount,
        RevokeSessions = RevokeSessions,
        ConvertMailboxToShared = HasMailbox && ConvertMailboxToShared,
        MailboxDelegateUpn = HasMailbox && GrantMailboxAccess ? MailboxDelegateUpn : null,
        AutoReplyMessage = HasMailbox && SetAutoReply ? AutoReplyMessage : null,
        RemoveGroups = RemoveGroups,
        LeaversOu = HasAdAccount && MoveToLeaversOu ? LeaversOu : null,
        RemoveLicenses = RemoveLicenses && !IsDelayingLicenses,
        Scripts = Scripts.Where(x => x.IsSelected).Select(x => _automation.Scripts.First(s => s.Id == x.Id)).ToList(),
    };

    private bool IsDelayingLicenses => CanDelayLicenseRemoval && RemoveLicenses && DelayLicenseRemoval;

    /// <summary>Keeps the default reply matching whether there is a delegate, unless the admin wrote their own.</summary>
    partial void OnGrantMailboxAccessChanged(bool value)
    {
        if (AutoReplyMessage is OffboardingOptions.DefaultAutoReply or OffboardingOptions.DefaultAutoReplyWithoutDelegate)
        {
            AutoReplyMessage = value ? OffboardingOptions.DefaultAutoReply : OffboardingOptions.DefaultAutoReplyWithoutDelegate;
        }
    }

    protected override void OnPropertyChanged(System.ComponentModel.PropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);
        if (Stage == OffboardingStage.Configure && e.PropertyName is not (nameof(Stage) or nameof(ValidationErrors)))
        {
            Validate();
        }
    }

    private void Validate()
    {
        var errors = new List<string>(OffboardingPlanner.Validate(_user, BuildOptions()));
        if (HasMailbox && GrantMailboxAccess && string.IsNullOrWhiteSpace(MailboxDelegateUpn))
        {
            errors.Add("Enter who should get access to the mailbox, or untick that step.");
        }

        if (HasAdAccount && MoveToLeaversOu && string.IsNullOrWhiteSpace(LeaversOu))
        {
            errors.Add("Enter the leavers OU, or untick that step.");
        }

        if (HasMailbox && SetAutoReply && string.IsNullOrWhiteSpace(AutoReplyMessage))
        {
            errors.Add("Enter the automatic reply, or untick that step.");
        }

        if (IsDelayingLicenses && LicenseRemovalDelayDays is < 1 or > 365)
        {
            errors.Add("Remove licenses after 1 to 365 days.");
        }

        if (!errors.SequenceEqual(ValidationErrors))
        {
            ValidationErrors.Clear();
            foreach (var error in errors)
            {
                ValidationErrors.Add(error);
            }

            ReviewCommand.NotifyCanExecuteChanged();
        }
    }

    private bool CanReview() => Stage == OffboardingStage.Configure && ValidationErrors.Count == 0;

    [RelayCommand(CanExecute = nameof(CanReview))]
    private void Review()
    {
        _plan = _planner.Plan(_user, BuildOptions());

        Steps.Clear();
        foreach (var step in _plan.Steps)
        {
            Steps.Add(new OffboardingStepViewModel(step));
        }

        SkippedSteps.Clear();
        foreach (var skipped in _plan.Skipped)
        {
            SkippedSteps.Add($"{skipped.Title}: {skipped.Reason}");
        }

        if (IsDelayingLicenses)
        {
            SkippedSteps.Add($"Remove licenses: scheduled for {ScheduleActionOperation.Format(LicenseRemovalDue)}, {LicenseRemovalDelayDays} days after the run");
        }

        ReviewSummary = _plan.Steps.Count == 0
            ? "Nothing to do. Go back and pick at least one step."
            : $"{_plan.Steps.Count} steps, {_plan.ChangeCount} changes for {UserPrincipalName}. Nothing has been changed yet.";
        Confirmed = false;
        Stage = OffboardingStage.Review;
    }

    private bool CanGoBack() => Stage == OffboardingStage.Review;

    [RelayCommand(CanExecute = nameof(CanGoBack))]
    private void Back()
    {
        Confirmed = false;
        Stage = OffboardingStage.Configure;
        Validate();
    }

    private bool CanRun() => Stage == OffboardingStage.Review && Confirmed && _plan is { Steps.Count: > 0 };

    [RelayCommand(CanExecute = nameof(CanRun))]
    private async Task RunAsync(CancellationToken cancellationToken)
    {
        Stage = OffboardingStage.Running;
        ResultSummary = "Running…";

        var outcomes = await _executor.RunAsync(
            _plan!,
            _session,
            (index, outcome) => Steps[index].Update(outcome),
            cancellationToken);

        var failed = outcomes.Count(o => o.Status == StepStatus.Failed);
        var notRun = outcomes.Count(o => o.Status == StepStatus.NotRun);
        Succeeded = failed == 0 && notRun == 0;
        ResultSummary = Succeeded
            ? $"{DisplayName} is offboarded. All {outcomes.Count} steps succeeded."
            : $"{failed} of {outcomes.Count} steps failed{(notRun > 0 ? $" and {notRun} did not run" : "")}. " +
              "Fix the cause and finish the failed steps by hand or run offboarding again; steps that succeeded are skipped next time.";
        if (IsDelayingLicenses)
        {
            ResultSummary += " " + await ScheduleLicenseRemovalAsync(cancellationToken);
        }

        Stage = OffboardingStage.Done;
        Completed?.Invoke(this, EventArgs.Empty);
    }

    private DateTimeOffset LicenseRemovalDue => _automation.Clock.GetUtcNow().AddDays(LicenseRemovalDelayDays);

    private async Task<string> ScheduleLicenseRemovalAsync(CancellationToken cancellationToken)
    {
        var action = new ScheduledAction(
            Guid.NewGuid().ToString("N"),
            ScheduledActionKind.RemoveLicenses,
            _user.Summary.Id,
            UserPrincipalName,
            DisplayName,
            LicenseRemovalDue,
            _automation.Clock.GetUtcNow(),
            _session.AdminUpn,
            Note: "Offboarding");
        var result = await _automation.Runner!.RunAsync(new ScheduleActionOperation(_automation.Schedule!, action), _session, cancellationToken);
        return result.Succeeded
            ? $"Licenses will be removed on {ScheduleActionOperation.Format(action.DueAt)}."
            : $"The license removal could not be scheduled: {result.Error} Remove the licenses by hand.";
    }
}

/// <summary>One step of the checklist on the review and run pages.</summary>
public sealed partial class OffboardingStepViewModel(OffboardingStep step) : ObservableObject
{
    public string Title { get; } = step.Title;

    public string? Warning { get; } = step.Warning;

    public bool HasWarning => Warning is not null;

    public IReadOnlyList<string> Changes { get; } = step.Changes.Select(Describe).ToList();

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StatusText))]
    public partial StepStatus Status { get; private set; } = StepStatus.Pending;

    [ObservableProperty]
    public partial string? Error { get; private set; }

    public string StatusText => Status switch
    {
        StepStatus.Pending => "Waiting",
        StepStatus.Running => "Running…",
        StepStatus.Succeeded => "Done",
        StepStatus.Failed => "Failed",
        StepStatus.NotRun => "Not run",
        _ => Status.ToString(),
    };

    internal void Update(StepOutcome outcome)
    {
        Status = outcome.Status;
        Error = outcome.Error;
    }

    internal static string Describe(PlannedChange change) => (change.Before, change.After) switch
    {
        (null, null) => change.What,
        (null, var after) => $"{change.What}: add {after}",
        (var before, null) => $"{change.What}: remove {before}",
        var (before, after) => $"{change.What}: {before} → {after}",
    };
}
