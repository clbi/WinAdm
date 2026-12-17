using System.Windows;
using Microsoft.Extensions.DependencyInjection;
using WinAdm.Core.Abstractions;
using WinAdm.Demo;
using WinAdm.Presentation.Dialogs;
using WinAdm.Presentation.ViewModels;

namespace WinAdm.App;

public partial class App : Application
{
    private ServiceProvider? _services;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        // Only demo mode exists so far. Live mode (MSAL + Graph + LDAP) registers its own implementations here.
        var services = new ServiceCollection();
        services.AddSingleton(TimeProvider.System);
        services.AddSingleton<DemoData>();
        services.AddSingleton<IAuthenticator, DemoAuthenticator>();
        services.AddSingleton<IDirectoryProvider>(sp => new DemoDirectoryProvider(sp.GetRequiredService<DemoData>()));
        services.AddSingleton<IAuditLog, InMemoryAuditLog>();
        services.AddSingleton<OperationRunner>();
        services.AddSingleton<IDirectoryWriter>(sp => new DemoDirectoryWriter(sp.GetRequiredService<DemoData>(), sp.GetRequiredService<TimeProvider>()));
        services.AddSingleton<IOperationDialogs, WpfOperationDialogs>();
        services.AddSingleton<QuickActionsViewModel>();
        services.AddSingleton(sp => new MainViewModel(
            sp.GetRequiredService<IAuthenticator>(), sp.GetRequiredService<IDirectoryProvider>(), sp.GetRequiredService<QuickActionsViewModel>()));
        services.AddSingleton<MainWindow>();
        _services = services.BuildServiceProvider();

        _services.GetRequiredService<MainWindow>().Show();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _services?.Dispose();
        base.OnExit(e);
    }
}
