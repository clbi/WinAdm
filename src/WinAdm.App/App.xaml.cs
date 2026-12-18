using System.IO;
using System.Windows;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using WinAdm.Core.Abstractions;
using WinAdm.Composition;
using WinAdm.Core.Configuration;
using WinAdm.Core.Profiles;
using WinAdm.Presentation.Dialogs;
using WinAdm.Presentation.ViewModels;
using WinAdm.Presentation.ViewModels.Automation;
using WinAdm.Presentation.ViewModels.HrImport;
using WinAdm.Presentation.ViewModels.Devices;
using WinAdm.Presentation.ViewModels.Customers;
using WinAdm.Presentation.ViewModels.Onboarding;

namespace WinAdm.App;

public partial class App : Application
{
    private static readonly string DataDirectory = WinAdmPaths.Default.RoamingData;

    private CustomerWorkspaces? _workspaces;
    private CustomerWorkspaceHost? _host;
    private CustomerSwitcherViewModel? _switcher;
    private CustomersWindow? _customers;

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        // Hidden windows of other customers stay open, so the app ends when the window in front closes.
        ShutdownMode = ShutdownMode.OnExplicitShutdown;
        var paths = WinAdmPaths.Default;
        var (settings, errors) = LoadSettings();

        _workspaces = new CustomerWorkspaces(paths, AddWindows, () => _host?.ActiveHandle ?? IntPtr.Zero, settings.Roles);
        _host = new CustomerWorkspaceHost(_workspaces, Shutdown);
        _switcher = new CustomerSwitcherViewModel(new JsonProfileStore(paths.Profiles), _host);

        try
        {
            await _switcher.InitializeAsync(() => SeedProfiles(settings, errors));
        }
        catch (Exception ex)
        {
            MessageBox.Show($"WinAdm could not read its customer list:\n\n{ex.Message}\n\nFix or delete {paths.Profiles} and restart.",
                "WinAdm", MessageBoxButton.OK, MessageBoxImage.Error);
            Shutdown();
            return;
        }

        if (_switcher.Active is null)
        {
            MessageBox.Show($"No customer could be opened:\n\n{_switcher.ErrorText}\n\nFix or delete {paths.Profiles} and restart.",
                "WinAdm", MessageBoxButton.OK, MessageBoxImage.Error);
            Shutdown();
        }
    }

    /// <summary>The WPF parts of one customer's workspace, added on top of <see cref="WinAdmServices.AddWinAdm"/>.</summary>
    private void AddWindows(IServiceCollection services, ConnectionProfile profile)
    {
        services.AddSingleton<IOperationDialogs, WpfOperationDialogs>();
        services.AddSingleton<ITypedConfirmation, WpfTypedConfirmation>();
        services.AddSingleton<IFileSaveDialog, WpfFileSaveDialog>();
        services.AddTransient<TemplatesWindow>();
        services.AddSingleton<Func<TemplatesWindow>>(sp => () => sp.GetRequiredService<TemplatesWindow>());
        services.AddTransient<AuditLogWindow>();
        services.AddSingleton<Func<AuditLogWindow>>(sp => () => sp.GetRequiredService<AuditLogWindow>());
        services.AddTransient<ScriptsWindow>();
        services.AddSingleton(sp => new AutomationServices(
            () => sp.GetRequiredService<ScriptsWindow>(),
            sp.GetService<ScheduledActionsViewModel>(),
            sp.GetService<ScheduleActionViewModelFactory>(),
            sp.GetService<ScheduleMonitor>()));
        services.AddTransient<SecurityOverviewWindow>();
        services.AddTransient<LicenseOptimizationWindow>();
        services.AddSingleton<ReportWindows>();

        // Offboarding and the new-user wizard are registered only when the app can write.
        services.AddSingleton(sp => new MainWindow(
            sp.GetRequiredService<MainViewModel>(),
            sp.GetService<OffboardingViewModelFactory>(),
            sp.GetRequiredService<Func<AuditLogWindow>>(),
            sp.GetService<Func<Session, NewUserWizardViewModel>>(),
            sp.GetRequiredService<Func<TemplatesWindow>>(),
            sp.GetRequiredService<AutomationServices>(),
            sp.GetRequiredService<DevicesViewModelFactory>(),
            sp.GetRequiredService<ReportWindows>(),
            _switcher!,
            OpenCustomers,
            sp.GetService<Func<Session, HrImportViewModel>>()));
    }

    private void OpenCustomers()
    {
        if (_customers is null)
        {
            // Not owned by a main window: editing the open customer replaces its window, which would close owned windows.
            _customers = new CustomersWindow(new CustomersViewModel(_switcher!, DemoProfiles.Companies));
            _customers.Closed += (_, _) => _customers = null;
            _customers.Show();
        }
        else
        {
            _customers.Activate();
        }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _workspaces?.Dispose();
        base.OnExit(e);
    }

    /// <summary>
    /// appsettings.json next to the exe, then %APPDATA%\WinAdm\settings.json, then WINADM_* environment variables.
    /// Roles are read from here on every start. The tenant is read only the first time WinAdm runs with customer
    /// profiles, to become the first customer; after that customers live in profiles.json.
    /// </summary>
    private static (WinAdmSettings Settings, IReadOnlyList<string> Errors) LoadSettings()
    {
        var configuration = new ConfigurationBuilder()
            .SetBasePath(AppContext.BaseDirectory)
            .AddJsonFile("appsettings.json", optional: true)
            .AddJsonFile(Path.Combine(DataDirectory, "settings.json"), optional: true)
            .AddEnvironmentVariables("WINADM_")
            .Build();

        try
        {
            var settings = configuration.Get<WinAdmSettings>() ?? new WinAdmSettings();
            return (settings, settings.Validate());
        }
        catch (InvalidOperationException ex)
        {
            return (new WinAdmSettings(), [ex.Message]);
        }
    }

    /// <summary>The first customer list: the settings.json tenant if it is usable, and the demo customers.</summary>
    private static ProfileList SeedProfiles(WinAdmSettings settings, IReadOnlyList<string> errors)
    {
        if (errors.Count > 0)
        {
            MessageBox.Show(
                "WinAdm cannot connect to your tenant because the settings are incomplete:\n\n" +
                string.Join("\n", errors.Select(e => "• " + e)) +
                "\n\nStarting with the demo customers. Add your tenant under Customers… in the top bar.",
                "WinAdm settings",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
        }

        return ProfileSeeder.Seed(errors.Count == 0 ? settings : new WinAdmSettings(), DemoProfiles.All);
    }
}
