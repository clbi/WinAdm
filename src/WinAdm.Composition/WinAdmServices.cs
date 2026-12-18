using Microsoft.Extensions.DependencyInjection;
using WinAdm.Core.Abstractions;
using WinAdm.Core.Configuration;
using WinAdm.Core.Devices;
using WinAdm.Core.Onboarding;
using WinAdm.Demo;
using WinAdm.Graph;
using WinAdm.Presentation.Dialogs;
using WinAdm.Presentation.ViewModels;
using WinAdm.Presentation.ViewModels.Devices;
using WinAdm.Presentation.ViewModels.Onboarding;
using WinAdm.Storage;

namespace WinAdm.Composition;

/// <summary>Where WinAdm keeps its local files. Tests pass a temporary folder.</summary>
public sealed record WinAdmPaths(string LocalData, string RoamingData)
{
    public static WinAdmPaths Default { get; } = new(
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "WinAdm"),
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "WinAdm"));

    public string Templates(string tenantKey) =>
        Path.Combine(LocalData, "Templates", string.Concat(tenantKey.Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c)));
}

/// <summary>
/// Everything WinAdm registers except WPF windows and dialogs, so both modes can be checked by tests on any OS.
/// The app adds <see cref="IOperationDialogs"/> and its windows on top.
/// </summary>
public static class WinAdmServices
{
    public static IServiceCollection AddWinAdm(this IServiceCollection services, WinAdmSettings settings, WinAdmPaths paths, Func<IntPtr>? parentWindow = null)
    {
        services.AddSingleton(TimeProvider.System);
        services.AddSingleton(settings);

        if (settings.Mode == ConnectionMode.Live)
        {
            AddLive(services, settings.Entra, paths, parentWindow);
        }
        else
        {
            AddDemo(services, paths);
        }

        // Demo changes go to their own file so they never mix with changes made in a real tenant.
        var auditFile = settings.Mode == ConnectionMode.Live ? "audit.db" : "audit-demo.db";
        services.AddSingleton<IAuditLog>(_ => new SqliteAuditLog(Path.Combine(paths.LocalData, auditFile)));
        services.AddSingleton<OperationRunner>();
        services.AddSingleton(sp => new MainViewModel(
            sp.GetRequiredService<IAuthenticator>(), sp.GetRequiredService<IDirectoryProvider>(), sp.GetService<QuickActionsViewModel>()));
        services.AddTransient<TemplatesViewModel>();
        services.AddTransient<AuditLogViewModel>();

        // Intune devices: the list, BitLocker keys and LAPS are reads and work in both modes. Remote actions
        // (sync, lock, retire, wipe) are writes and only exist where IDeviceActions is registered.
        services.AddSingleton(sp => new DevicesViewModelFactory(
            sp.GetRequiredService<IDeviceInventory>(),
            sp.GetRequiredService<OperationRunner>(),
            sp.GetRequiredService<IOperationDialogs>(),
            sp.GetRequiredService<ITypedConfirmation>(),
            sp.GetRequiredService<TimeProvider>(),
            sp.GetService<IDeviceActions>()));
        return services;
    }

    private static void AddDemo(IServiceCollection services, WinAdmPaths paths)
    {
        services.AddSingleton<DemoData>();
        services.AddSingleton<IAuthenticator, DemoAuthenticator>();
        services.AddSingleton<IDirectoryProvider>(sp => new DemoDirectoryProvider(sp.GetRequiredService<DemoData>()));

        // Onboarding templates are kept per tenant, since they name its groups and licenses.
        services.AddSingleton<ITemplateStore>(_ =>
        {
            var store = new JsonTemplateStore(paths.Templates("demo"));
            Task.Run(() => DemoTemplates.SeedAsync(store)).GetAwaiter().GetResult();
            return store;
        });
        services.AddSingleton<IOnboardingCatalog, DemoOnboardingCatalog>();
        services.AddSingleton<DemoDeviceManagement>();
        services.AddSingleton<IDeviceInventory>(sp => sp.GetRequiredService<DemoDeviceManagement>());
        services.AddSingleton<IDeviceActions>(sp => sp.GetRequiredService<DemoDeviceManagement>());

        // Writes exist only in demo mode until a Graph/AD writer is built. Everything that changes the directory
        // is registered here, so live mode cannot resolve it and the UI hides it (MainViewModel.CanWrite).
        services.AddSingleton<IDirectoryWriter>(sp => new DemoDirectoryWriter(sp.GetRequiredService<DemoData>(), sp.GetRequiredService<TimeProvider>()));
        services.AddSingleton<QuickActionsViewModel>();
        services.AddSingleton(new OffboardingDefaults(DemoData.LeaversOu));
        services.AddSingleton<OffboardingViewModelFactory>();
        services.AddSingleton<Func<Session, NewUserWizardViewModel>>(sp => session => new NewUserWizardViewModel(
            sp.GetRequiredService<ITemplateStore>(),
            sp.GetRequiredService<IDirectoryProvider>(),
            sp.GetRequiredService<IDirectoryWriter>(),
            sp.GetRequiredService<OperationRunner>(),
            session));
    }

    private static void AddLive(IServiceCollection services, EntraSettings entra, WinAdmPaths paths, Func<IntPtr>? parentWindow)
    {
        services.AddSingleton<IEntraTokenSource>(_ =>
            MsalTokenSource.Create(entra, parentWindow, Path.Combine(paths.RoamingData, "cache")));
        services.AddSingleton(sp => GraphAccessTokenProvider.CreateClient(sp.GetRequiredService<IEntraTokenSource>()));
        services.AddSingleton<IAuthenticator, LiveAuthenticator>();
        services.AddSingleton<IDirectoryProvider, GraphDirectoryProvider>();
        services.AddSingleton<GraphDeviceManagement>();
        services.AddSingleton<IDeviceInventory>(sp => sp.GetRequiredService<GraphDeviceManagement>());

        // Until the live catalog exists, the template editor offers groups only; OUs, licenses and domains are typed in.
        services.AddSingleton<ITemplateStore>(new JsonTemplateStore(paths.Templates(entra.TenantId)));
        services.AddSingleton<IOnboardingCatalog, EmptyOnboardingCatalog>();
    }
}
