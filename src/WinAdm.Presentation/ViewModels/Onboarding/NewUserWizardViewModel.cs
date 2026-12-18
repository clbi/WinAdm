using System.Collections.ObjectModel;
using System.ComponentModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using WinAdm.Core.Abstractions;
using WinAdm.Core.Model;
using WinAdm.Core.Onboarding;
using WinAdm.Core.Operations;
using WinAdm.Core.Scripts;

namespace WinAdm.Presentation.ViewModels.Onboarding;

public enum WizardStep
{
    ChooseTemplate,
    EnterDetails,
    Review,
    Done,
}

/// <summary>
/// The new-user wizard: choose a template, type in the person, review every change, create.
/// The names are re-planned on every keystroke, so the admin sees the final UPN, SAM and mail before reviewing.
/// </summary>
public sealed partial class NewUserWizardViewModel : ObservableObject
{
    private readonly ITemplateStore _store;
    private readonly IDirectoryProvider _directory;
    private readonly IDirectoryWriter _writer;
    private readonly OperationRunner _runner;
    private readonly Session _session;
    private readonly Func<string> _generatePassword;
    private readonly IScriptStore? _scripts;
    private readonly IScriptHost? _scriptHost;
    private OnboardingPlanner _planner = new([]);
    private string _password;
    private CreateUserOperation? _operation;

    public NewUserWizardViewModel(
        ITemplateStore store,
        IDirectoryProvider directory,
        IDirectoryWriter writer,
        OperationRunner runner,
        Session session,
        Func<string>? generatePassword = null,
        IScriptStore? scripts = null,
        IScriptHost? scriptHost = null)
    {
        _scripts = scripts;
        _scriptHost = scriptHost;
        _store = store;
        _directory = directory;
        _writer = writer;
        _runner = runner;
        _session = session;
        _generatePassword = generatePassword ?? (() => PasswordGenerator.Generate());
        _password = _generatePassword();
    }

    /// <summary>Raised after an account has been created, so the main window can reload the directory.</summary>
    public event EventHandler<string>? UserCreated;

    public ObservableCollection<OnboardingTemplate> Templates { get; } = [];

    public ObservableCollection<UserSummary> Managers { get; } = [];

    public ObservableCollection<PlannedChange> Changes { get; } = [];

    /// <summary>One line per custom script the template ran after creating the account, with its output or error.</summary>
    public ObservableCollection<string> ScriptResults { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StepTitle), nameof(NextLabel), nameof(CanGoBack), nameof(IsChooseTemplate), nameof(IsEnterDetails), nameof(IsReview), nameof(IsDone))]
    [NotifyCanExecuteChangedFor(nameof(NextCommand), nameof(BackCommand))]
    public partial WizardStep Step { get; private set; }

    public bool IsChooseTemplate => Step == WizardStep.ChooseTemplate;

    public bool IsEnterDetails => Step == WizardStep.EnterDetails;

    public bool IsReview => Step == WizardStep.Review;

    public bool IsDone => Step == WizardStep.Done;

    public string StepTitle => Step switch
    {
        WizardStep.ChooseTemplate => "1. Choose a template",
        WizardStep.EnterDetails => "2. Who is starting?",
        WizardStep.Review => "3. Review the changes",
        _ => Succeeded ? "Done" : "Something went wrong",
    };

    public string NextLabel => Step == WizardStep.Review ? "Create user" : "Next";

    public bool CanGoBack => Step is WizardStep.EnterDetails or WizardStep.Review;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(NextCommand))]
    public partial OnboardingTemplate? SelectedTemplate { get; set; }

    [ObservableProperty] public partial string FirstName { get; set; } = string.Empty;
    [ObservableProperty] public partial string LastName { get; set; } = string.Empty;
    [ObservableProperty] public partial string Department { get; set; } = string.Empty;
    [ObservableProperty] public partial string JobTitle { get; set; } = string.Empty;
    [ObservableProperty] public partial string Office { get; set; } = string.Empty;
    [ObservableProperty] public partial string MobilePhone { get; set; } = string.Empty;
    [ObservableProperty] public partial UserSummary? Manager { get; set; }

    /// <summary>Typed-in names that replace what the template would give. Empty means use the template.</summary>
    [ObservableProperty] public partial string UpnOverride { get; set; } = string.Empty;
    [ObservableProperty] public partial string SamOverride { get; set; } = string.Empty;
    [ObservableProperty] public partial string MailOverride { get; set; } = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ResolvedUpn), nameof(ResolvedSam), nameof(ResolvedMail), nameof(ResolvedDisplayName), nameof(Errors), nameof(Warnings), nameof(HasSam))]
    [NotifyCanExecuteChangedFor(nameof(NextCommand))]
    public partial OnboardingPlan? Plan { get; private set; }

    public string ResolvedDisplayName => Plan?.User.DisplayName ?? string.Empty;

    public string ResolvedUpn => Plan?.User.UserPrincipalName ?? string.Empty;

    public string ResolvedSam => Plan?.User.SamAccountName ?? string.Empty;

    public string ResolvedMail => Plan?.User.Mail ?? string.Empty;

    public bool HasSam => SelectedTemplate?.Home != AccountHome.CloudOnly;

    /// <summary>Errors are only shown once both names are typed, so the form does not start out red.</summary>
    public IReadOnlyList<string> Errors => Plan is null || (FirstName.Trim().Length == 0 && LastName.Trim().Length == 0) ? [] : Plan.Errors;

    public IReadOnlyList<string> Warnings => Plan?.Warnings ?? [];

    [ObservableProperty] public partial bool IsBusy { get; private set; }
    [ObservableProperty] public partial string StatusText { get; private set; } = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StepTitle))]
    public partial bool Succeeded { get; private set; }

    [ObservableProperty] public partial string ResultText { get; private set; } = string.Empty;

    /// <summary>Shown once on the last page so the admin can hand it over. Never logged.</summary>
    [ObservableProperty] public partial string InitialPassword { get; private set; } = string.Empty;

    [RelayCommand]
    private async Task LoadAsync(CancellationToken cancellationToken)
    {
        IsBusy = true;
        try
        {
            StatusText = "Loading templates and directory…";
            var templates = await _store.ListAsync(cancellationToken);
            Templates.Clear();
            foreach (var t in templates)
            {
                Templates.Add(t);
            }

            await ReloadDirectoryAsync(cancellationToken);
            SelectedTemplate ??= Templates.FirstOrDefault();
            StatusText = Templates.Count == 0 ? "There are no templates yet. Create one under Templates first." : string.Empty;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            StatusText = $"Could not load: {ex.Message}";
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand(CanExecute = nameof(CanGoNext))]
    private async Task NextAsync()
    {
        switch (Step)
        {
            case WizardStep.ChooseTemplate:
                Step = WizardStep.EnterDetails;
                Replan();
                break;
            case WizardStep.EnterDetails:
                _operation = new CreateUserOperation(Plan!, _writer);
                Changes.Clear();
                foreach (var change in await _operation.PreviewAsync())
                {
                    Changes.Add(change);
                }

                foreach (var script in Plan!.Template.ScriptSteps)
                {
                    Changes.Add(new PlannedChange(Plan.User.UserPrincipalName, "Custom script", null, script.Name));
                }

                Step = WizardStep.Review;
                break;
            case WizardStep.Review:
                await CreateAsync();
                break;
        }
    }

    private bool CanGoNext() => !IsBusy && Step switch
    {
        WizardStep.ChooseTemplate => SelectedTemplate is not null,
        WizardStep.EnterDetails => Plan?.CanCreate == true,
        WizardStep.Review => _operation is not null,
        _ => false,
    };

    [RelayCommand(CanExecute = nameof(CanGoBack))]
    private void Back() => Step = Step == WizardStep.Review ? WizardStep.EnterDetails : WizardStep.ChooseTemplate;

    /// <summary>Starts over with the same template, for a batch of new starters.</summary>
    [RelayCommand]
    private void CreateAnother()
    {
        FirstName = LastName = JobTitle = MobilePhone = UpnOverride = SamOverride = MailOverride = string.Empty;
        Manager = null;
        InitialPassword = ResultText = string.Empty;
        Changes.Clear();
        ScriptResults.Clear();
        _operation = null;
        _password = _generatePassword();
        Step = WizardStep.EnterDetails;
        Replan();
    }

    private async Task CreateAsync()
    {
        IsBusy = true;
        NextCommand.NotifyCanExecuteChanged();
        try
        {
            StatusText = "Creating…";
            var operation = _operation!;
            var result = await _runner.RunAsync(operation, _session);
            Succeeded = result.Succeeded;
            InitialPassword = operation.CreatedUserId is null ? string.Empty : operation.Plan.User.InitialPassword;
            ResultText = result.Succeeded
                ? $"{operation.Plan.User.DisplayName} was created as {operation.Plan.User.UserPrincipalName}. {result.Applied.Count} changes made."
                : operation.CreatedUserId is null
                    ? $"Nothing was created. {result.Error}"
                    : $"The account was created but not finished. {result.Error} Finish the remaining steps by hand; the changes below were made.";

            Changes.Clear();
            foreach (var change in result.Applied)
            {
                Changes.Add(change);
            }

            ScriptResults.Clear();
            if (result.Succeeded && operation.CreatedUserId is { } createdId && operation.Plan.Template.ScriptSteps.Count > 0)
            {
                StatusText = "Running scripts…";
                var failed = await RunScriptsAsync(operation.Plan, createdId);
                ResultText += failed == 0
                    ? $" {ScriptResults.Count} script{(ScriptResults.Count == 1 ? "" : "s")} ran."
                    : $" {failed} of {ScriptResults.Count} scripts failed; see below.";
            }

            if (operation.CreatedUserId is not null)
            {
                UserCreated?.Invoke(this, operation.CreatedUserId);
                await ReloadDirectoryAsync(CancellationToken.None);
            }

            Step = WizardStep.Done;
            StatusText = string.Empty;
        }
        finally
        {
            IsBusy = false;
            NextCommand.NotifyCanExecuteChanged();
        }
    }

    /// <summary>Runs the template's scripts for the new account, each audited on its own. Returns how many failed.</summary>
    private async Task<int> RunScriptsAsync(OnboardingPlan plan, string userId)
    {
        var failed = 0;
        var context = new ScriptContext(userId, plan.User.UserPrincipalName, plan.User.DisplayName, plan.User.Mail, plan.User.SamAccountName, ScriptTrigger.Onboarding);
        foreach (var step in plan.Template.ScriptSteps)
        {
            var script = _scripts is null ? null : await _scripts.GetAsync(step.Id);
            if (script is null || _scriptHost is null)
            {
                failed++;
                ScriptResults.Add($"{step.Name}: not run, {(_scriptHost is null ? "scripts cannot run in this mode" : "the script has been deleted")}.");
                continue;
            }

            var run = new RunScriptOperation(_scriptHost, script, context);
            var result = await _runner.RunAsync(run, _session);
            if (result.Succeeded)
            {
                Changes.Add(run.Change);
                ScriptResults.Add($"{script.Name}: {(string.IsNullOrWhiteSpace(run.LastRun?.Output) ? "done" : run.LastRun!.Output)}");
            }
            else
            {
                failed++;
                ScriptResults.Add($"{script.Name}: failed. {run.LastRun?.Error ?? result.Error}");
            }
        }

        return failed;
    }

    private async Task ReloadDirectoryAsync(CancellationToken cancellationToken)
    {
        var objects = await _directory.LoadAllAsync(cancellationToken);
        _planner = new OnboardingPlanner(objects);
        Managers.Clear();
        foreach (var user in objects.OfType<UserSummary>().Where(u => u.Enabled).OrderBy(u => u.DisplayName, StringComparer.CurrentCultureIgnoreCase))
        {
            Managers.Add(user);
        }
    }

    protected override void OnPropertyChanged(PropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);
        if (e.PropertyName is nameof(FirstName) or nameof(LastName) or nameof(Department) or nameof(JobTitle) or nameof(Office)
            or nameof(MobilePhone) or nameof(Manager) or nameof(UpnOverride) or nameof(SamOverride) or nameof(MailOverride) or nameof(SelectedTemplate))
        {
            Replan();
        }
    }

    partial void OnSelectedTemplateChanged(OnboardingTemplate? value)
    {
        Department = value?.Department ?? string.Empty;
        JobTitle = value?.JobTitle ?? string.Empty;
        Office = value?.Office ?? string.Empty;
    }

    private void Replan()
    {
        if (SelectedTemplate is null || Step == WizardStep.Done)
        {
            return;
        }

        Plan = _planner.Plan(
            SelectedTemplate,
            new NewUserRequest(FirstName, LastName, Department, JobTitle, Office, MobilePhone, Manager?.Id, UpnOverride, SamOverride, MailOverride),
            _password);
    }
}
