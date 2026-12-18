using System.Windows;
using WinAdm.Core.Abstractions;
using WinAdm.Presentation.ViewModels;
using WinAdm.Presentation.ViewModels.Automation;
using WinAdm.Presentation.ViewModels.HrImport;
using WinAdm.Presentation.ViewModels.Devices;
using WinAdm.Presentation.ViewModels.Customers;
using WinAdm.Presentation.ViewModels.Onboarding;

namespace WinAdm.App;

public partial class MainWindow : Window
{
    private readonly MainViewModel _viewModel;
    private readonly OffboardingViewModelFactory? _offboarding;
    private readonly Func<AuditLogWindow> _createChangeLog;
    private readonly Func<Session, NewUserWizardViewModel>? _createWizard;
    private readonly Func<TemplatesWindow> _createTemplates;
    private readonly Func<Session, HrImportViewModel>? _createHrImport;
    private readonly ReportWindows _reports;
    private readonly Action _openCustomers;
    private AuditLogWindow? _changeLog;
    private TemplatesWindow? _templates;
    private readonly AutomationServices _automation;
    private readonly DevicesViewModelFactory _devices;
    private ScriptsWindow? _scripts;
    private ScheduledActionsWindow? _schedule;

    public MainWindow(
        MainViewModel viewModel,
        OffboardingViewModelFactory? offboarding,
        Func<AuditLogWindow> createChangeLog,
        Func<Session, NewUserWizardViewModel>? createWizard,
        Func<TemplatesWindow> createTemplates,
        AutomationServices automation,
        DevicesViewModelFactory devices,
        ReportWindows reports,
        CustomerSwitcherViewModel customers,
        Action openCustomers,
        Func<Session, HrImportViewModel>? createHrImport = null)
    {
        InitializeComponent();
        DataContext = _viewModel = viewModel;
        CustomerBar.DataContext = customers;
        _openCustomers = openCustomers;
        _offboarding = offboarding;
        _createChangeLog = createChangeLog;
        _createWizard = createWizard;
        _createTemplates = createTemplates;
        _automation = automation;
        _createHrImport = createHrImport;
        _reports = reports;
        _devices = devices;
        AttachSchedule();
    }

    /// <summary>Runs due scheduled actions while signed in, and reloads what they changed.</summary>
    private void AttachSchedule()
    {
        if (_automation.Monitor is not { } monitor)
        {
            return;
        }

        if (_automation.Schedule is { } schedule)
        {
            schedule.Changed = _ => _viewModel.ReloadSelectedUserAsync();
        }

        _viewModel.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(MainViewModel.Session) or nameof(MainViewModel.CanSchedule))
            {
                // Due actions run as whoever is signed in, so only while that person may schedule them.
                monitor.Attach(_viewModel.CanSchedule ? _viewModel.Session : null);
                if (_automation.Schedule is not null)
                {
                    _automation.Schedule.Session = _viewModel.Session;
                }
            }
        };
        monitor.Ran += async (_, finished) =>
        {
            var failed = finished.Count(a => a.Status == WinAdm.Core.Scheduling.ScheduledActionStatus.Failed);
            ScheduledButton.Content = failed == 0 ? $"Scheduled ({finished.Count} ran)" : $"Scheduled ({failed} failed)";
            ScheduledButton.ToolTip = string.Join(Environment.NewLine, finished.Select(a => $"{a.Title} for {a.UserDisplayName}: {a.Status}. {a.Result}"));
            if (_automation.Schedule is not null)
            {
                await _automation.Schedule.LoadAsync();
            }

            await _viewModel.ReloadSelectedUserAsync();
        };
        Closed += (_, _) => monitor.Attach(null);
    }

    private void OpenScripts_Click(object sender, RoutedEventArgs e)
    {
        if (_scripts is null)
        {
            _scripts = _automation.CreateScripts();
            _scripts.Owner = this;
            _scripts.Closed += (_, _) => _scripts = null;
            _scripts.Show();
        }
        else
        {
            _scripts.Activate();
        }
    }

    private void OpenSchedule_Click(object sender, RoutedEventArgs e)
    {
        if (_automation.Schedule is not { } schedule)
        {
            return;
        }

        ScheduledButton.Content = "Scheduled";
        if (_schedule is null)
        {
            _schedule = new ScheduledActionsWindow(schedule) { Owner = this };
            _schedule.Closed += (_, _) => _schedule = null;
            _schedule.Show();
        }
        else
        {
            _schedule.Activate();
        }
    }

    private async void Schedule_Click(object sender, RoutedEventArgs e)
    {
        if (_automation.ScheduleFactory is not { } factory || _viewModel.SelectedUser is not { } card || _viewModel.Session is not { } session)
        {
            return;
        }

        var dialog = await factory.CreateAsync(card.Details, session);
        dialog.Saved += async (_, _) =>
        {
            if (_automation.Schedule is not null)
            {
                await _automation.Schedule.LoadAsync();
            }
        };
        new ScheduleActionWindow(dialog) { Owner = this }.ShowDialog();
    }

    private void OpenHrImport_Click(object sender, RoutedEventArgs e)
    {
        if (_createHrImport is null || !_viewModel.CanCreateUsers || _viewModel.Session is not { } session)
        {
            return;
        }

        var import = _createHrImport(session);
        import.UsersCreated += async (_, _) => await _viewModel.ReloadDirectoryAsync(null);
        new HrImportWindow(import) { Owner = this }.Show();
    }

    private void OpenDevices_Click(object sender, RoutedEventArgs e)
    {
        if (_viewModel.SelectedUser is not { } card || _viewModel.Session is not { } session)
        {
            return;
        }

        new DevicesWindow(_devices.Create(card.Details, session)) { Owner = this }.Show();
    }

    private void OpenSecurity_Click(object sender, RoutedEventArgs e) => _reports.Show<SecurityOverviewWindow>(this);

    private void OpenLicenses_Click(object sender, RoutedEventArgs e) => _reports.Show<LicenseOptimizationWindow>(this);

    private void OpenCustomers_Click(object sender, RoutedEventArgs e) => _openCustomers();

    private void OpenNewUser_Click(object sender, RoutedEventArgs e)
    {
        if (_createWizard is null || !_viewModel.CanCreateUsers || _viewModel.Session is not { } session)
        {
            return;
        }

        var wizard = _createWizard(session);
        wizard.UserCreated += async (_, userId) => await _viewModel.ReloadDirectoryAsync(userId);
        new NewUserWizardWindow(wizard) { Owner = this }.Show();
    }

    private void OpenTemplates_Click(object sender, RoutedEventArgs e)
    {
        if (!_viewModel.CanEditTemplates)
        {
            return;
        }

        if (_templates is null)
        {
            _templates = _createTemplates();
            _templates.Owner = this;
            _templates.Closed += (_, _) => _templates = null;
            _templates.Show();
        }
        else
        {
            _templates.Activate();
        }
    }

    private void OpenChangeLog_Click(object sender, RoutedEventArgs e)
    {
        if (_changeLog is null)
        {
            _changeLog = _createChangeLog();
            _changeLog.Owner = this;
            _changeLog.Closed += (_, _) => _changeLog = null;
            _changeLog.Show();
        }
        else
        {
            _changeLog.Activate();
        }
    }

    private async void Offboard_Click(object sender, RoutedEventArgs e)
    {
        if (_offboarding is null || !_viewModel.CanOffboard || _viewModel.SelectedUser is not { } card || _viewModel.Session is not { } session)
        {
            return;
        }

        var wizard = await _offboarding.CreateAsync(card.Details, session);
        wizard.Completed += (_, _) => _ = _viewModel.ReloadSelectedUserAsync();
        new OffboardingWindow(wizard) { Owner = this }.ShowDialog();
    }
}
