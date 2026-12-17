using System.IO;
using System.Windows;
using System.Windows.Interop;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using WinAdm.Core.Abstractions;
using WinAdm.Core.Configuration;
using WinAdm.Core.Onboarding;
using WinAdm.Demo;
using WinAdm.Graph;
using WinAdm.Presentation.Dialogs;
using WinAdm.Presentation.ViewModels;
using WinAdm.Presentation.ViewModels.Onboarding;
using WinAdm.Storage;

namespace WinAdm.App;

public partial class App : Application
{
    private static readonly string DataDirectory =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "WinAdm");

    private ServiceProvider? _services;
    private IntPtr _mainWindowHandle;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        var settings = LoadSettings();

        var services = new ServiceCollection();
        services.AddSingleton(TimeProvider.System);
        services.AddSingleton(settings);
        if (settings.Mode == ConnectionMode.Live)
        {
            AddLive(services, settings.Entra);
        }
        else
        {
            AddDemo(services);
        }

        // Demo changes go to their own file so they never mix with changes made in a real tenant.
        var auditFile = settings.Mode == ConnectionMode.Live ? "audit.db" : "audit-demo.db";
        services.AddSingleton<IAuditLog>(_ => new SqliteAuditLog(SqliteAuditLog.DefaultPath(auditFile)));
        services.AddSingleton<OperationRunner>();
        services.AddSingleton<IDirectoryWriter>(sp => new DemoDirectoryWriter(sp.GetRequiredService<DemoData>(), sp.GetRequiredService<TimeProvider>()));
        services.AddSingleton(new OffboardingDefaults(DemoData.LeaversOu));
        services.AddSingleton<OffboardingViewModelFactory>();
        services.AddTransient<TemplatesViewModel>();
        services.AddTransient<TemplatesWindow>();
        services.AddSingleton<Func<TemplatesWindow>>(sp => () => sp.GetRequiredService<TemplatesWindow>());
        services.AddSingleton<Func<Session, NewUserWizardViewModel>>(sp => session => new NewUserWizardViewModel(
            sp.GetRequiredService<ITemplateStore>(),
            sp.GetRequiredService<IDirectoryProvider>(),
            sp.GetRequiredService<IDirectoryWriter>(),
            sp.GetRequiredService<OperationRunner>(),
            session));
        services.AddSingleton<IOperationDialogs, WpfOperationDialogs>();
        if (settings.Mode != ConnectionMode.Live)
        {
            // Quick actions write through the demo writer only; live mode stays read-only until a Graph/AD writer exists.
            services.AddSingleton<QuickActionsViewModel>();
        }

        services.AddSingleton(sp => new MainViewModel(
            sp.GetRequiredService<IAuthenticator>(), sp.GetRequiredService<IDirectoryProvider>(), sp.GetService<QuickActionsViewModel>()));
        services.AddTransient<AuditLogViewModel>();
        services.AddTransient<AuditLogWindow>();
        services.AddSingleton<Func<AuditLogWindow>>(sp => () => sp.GetRequiredService<AuditLogWindow>());
        services.AddSingleton<MainWindow>();
        _services = services.BuildServiceProvider();

        var window = _services.GetRequiredService<MainWindow>();
        window.SourceInitialized += (_, _) => _mainWindowHandle = new WindowInteropHelper(window).Handle;
        window.Show();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _services?.Dispose();
        base.OnExit(e);
    }

    private static void AddDemo(IServiceCollection services)
    {
        services.AddSingleton<DemoData>();
        services.AddSingleton<IAuthenticator, DemoAuthenticator>();
        services.AddSingleton<IDirectoryProvider>(sp => new DemoDirectoryProvider(sp.GetRequiredService<DemoData>()));

        // Onboarding templates are kept per tenant, since they name its groups and licenses.
        var templateStore = new JsonTemplateStore(JsonTemplateStore.DefaultDirectory("demo"));
        Task.Run(() => DemoTemplates.SeedAsync(templateStore)).GetAwaiter().GetResult();
        services.AddSingleton<ITemplateStore>(templateStore);
        services.AddSingleton<IOnboardingCatalog, DemoOnboardingCatalog>();
    }

    private void AddLive(IServiceCollection services, EntraSettings entra)
    {
        services.AddSingleton<IEntraTokenSource>(_ =>
            MsalTokenSource.Create(entra, () => _mainWindowHandle, Path.Combine(DataDirectory, "cache")));
        services.AddSingleton(sp => GraphAccessTokenProvider.CreateClient(sp.GetRequiredService<IEntraTokenSource>()));
        services.AddSingleton<IAuthenticator, LiveAuthenticator>();
        services.AddSingleton<IDirectoryProvider, GraphDirectoryProvider>();

        // Until the live catalog exists, the template editor offers groups only; OUs, licenses and domains are typed in.
        services.AddSingleton<ITemplateStore>(new JsonTemplateStore(JsonTemplateStore.DefaultDirectory(entra.TenantId)));
        services.AddSingleton<IOnboardingCatalog, EmptyOnboardingCatalog>();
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
