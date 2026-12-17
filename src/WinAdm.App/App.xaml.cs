using System.Windows;
using Microsoft.Extensions.DependencyInjection;
using WinAdm.Core.Abstractions;
using WinAdm.Core.Onboarding;
using WinAdm.Demo;
using WinAdm.Presentation.ViewModels;
using WinAdm.Presentation.ViewModels.Onboarding;
using WinAdm.Storage;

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
        // Demo changes go to their own file so they never mix with changes made in a real tenant.
        services.AddSingleton<IAuditLog>(_ => new SqliteAuditLog(SqliteAuditLog.DefaultPath("audit-demo.db")));
        services.AddSingleton<OperationRunner>();
        services.AddSingleton<IDirectoryWriter>(sp => new DemoDirectoryWriter(sp.GetRequiredService<DemoData>(), sp.GetRequiredService<TimeProvider>()));
        services.AddSingleton(new OffboardingDefaults(DemoData.LeaversOu));
        services.AddSingleton<OffboardingViewModelFactory>();

        // Onboarding templates are kept per tenant, since they name its groups and licenses.
        var templateStore = new JsonTemplateStore(JsonTemplateStore.DefaultDirectory("demo"));
        Task.Run(() => DemoTemplates.SeedAsync(templateStore)).GetAwaiter().GetResult();
        services.AddSingleton<ITemplateStore>(templateStore);
        services.AddSingleton<IOnboardingCatalog, DemoOnboardingCatalog>();
        services.AddTransient<TemplatesViewModel>();
        services.AddTransient<TemplatesWindow>();
        services.AddSingleton<Func<TemplatesWindow>>(sp => () => sp.GetRequiredService<TemplatesWindow>());
        services.AddSingleton<Func<Session, NewUserWizardViewModel>>(sp => session => new NewUserWizardViewModel(
            sp.GetRequiredService<ITemplateStore>(),
            sp.GetRequiredService<IDirectoryProvider>(),
            sp.GetRequiredService<IDirectoryWriter>(),
            sp.GetRequiredService<OperationRunner>(),
            session));
        services.AddSingleton<MainViewModel>();
        services.AddTransient<AuditLogViewModel>();
        services.AddTransient<AuditLogWindow>();
        services.AddSingleton<Func<AuditLogWindow>>(sp => () => sp.GetRequiredService<AuditLogWindow>());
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
