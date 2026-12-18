using System.IO;
using System.Windows;
using System.Windows.Interop;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using WinAdm.Core.Abstractions;
using WinAdm.Composition;
using WinAdm.Core.Configuration;
using WinAdm.Presentation.Dialogs;
using WinAdm.Presentation.ViewModels;
using WinAdm.Presentation.ViewModels.Automation;
using WinAdm.Presentation.ViewModels.Onboarding;

namespace WinAdm.App;

public partial class App : Application
{
    private static readonly string DataDirectory = WinAdmPaths.Default.RoamingData;

    private ServiceProvider? _services;
    private IntPtr _mainWindowHandle;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        var settings = LoadSettings();

        var services = new ServiceCollection();
        services.AddWinAdm(settings, WinAdmPaths.Default, () => _mainWindowHandle);
        services.AddSingleton<IOperationDialogs, WpfOperationDialogs>();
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

        // Offboarding and the new-user wizard are registered only when the app can write.
        services.AddSingleton(sp => new MainWindow(
            sp.GetRequiredService<MainViewModel>(),
            sp.GetService<OffboardingViewModelFactory>(),
            sp.GetRequiredService<Func<AuditLogWindow>>(),
            sp.GetService<Func<Session, NewUserWizardViewModel>>(),
            sp.GetRequiredService<Func<TemplatesWindow>>(),
            sp.GetRequiredService<AutomationServices>()));
        _services = services.BuildServiceProvider(new ServiceProviderOptions { ValidateOnBuild = true });

        var window = _services.GetRequiredService<MainWindow>();
        window.SourceInitialized += (_, _) => _mainWindowHandle = new WindowInteropHelper(window).Handle;
        window.Show();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _services?.Dispose();
        base.OnExit(e);
    }

    /// <summary>appsettings.json next to the exe, then %APPDATA%\WinAdm\settings.json, then WINADM_* environment variables.</summary>
    private static WinAdmSettings LoadSettings()
    {
        var configuration = new ConfigurationBuilder()
            .SetBasePath(AppContext.BaseDirectory)
            .AddJsonFile("appsettings.json", optional: true)
            .AddJsonFile(Path.Combine(DataDirectory, "settings.json"), optional: true)
            .AddEnvironmentVariables("WINADM_")
            .Build();

        WinAdmSettings settings;
        try
        {
            settings = configuration.Get<WinAdmSettings>() ?? new WinAdmSettings();
        }
        catch (InvalidOperationException ex)
        {
            return FallBackToDemo([ex.Message]);
        }

        var errors = settings.Validate();
        return errors.Count == 0 ? settings : FallBackToDemo(errors);
    }

    private static WinAdmSettings FallBackToDemo(IReadOnlyList<string> errors)
    {
        MessageBox.Show(
            "WinAdm cannot connect to your tenant because the settings are incomplete:\n\n" +
            string.Join("\n", errors.Select(e => "• " + e)) +
            $"\n\nEdit {Path.Combine(DataDirectory, "settings.json")} and restart. Starting in demo mode.",
            "WinAdm settings",
            MessageBoxButton.OK,
            MessageBoxImage.Warning);
        return new WinAdmSettings();
    }
}
