using Microsoft.Extensions.DependencyInjection;
using WinAdm.ActiveDirectory;
using WinAdm.Core.Abstractions;
using WinAdm.Core.Configuration;
using WinAdm.Core.Devices;
using WinAdm.Core.Onboarding;
using WinAdm.Core.Scheduling;
using WinAdm.Core.Scripts;
using WinAdm.Core.Reports;
using WinAdm.Core.Profiles;
using WinAdm.Demo;
using WinAdm.Graph;
using WinAdm.Presentation.Dialogs;
using WinAdm.Presentation.ViewModels;
using WinAdm.Presentation.ViewModels.Automation;
using WinAdm.Presentation.ViewModels.HrImport;
using WinAdm.Presentation.ViewModels.Devices;
using WinAdm.Presentation.ViewModels.Onboarding;
using WinAdm.Presentation.ViewModels.Reports;
using WinAdm.Storage;

namespace WinAdm.Composition;

/// <summary>Where WinAdm keeps its local files. Tests pass a temporary folder.</summary>
public sealed record WinAdmPaths(string LocalData, string RoamingData)
{
    public static WinAdmPaths Default { get; } = new(
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "WinAdm"),
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "WinAdm"));

    public string Templates(string tenantKey) =>
        Path.Combine(LocalData, "Templates", SafeName(tenantKey));

    public string Scripts(string tenantKey) => Path.Combine(LocalData, "Scripts", SafeName(tenantKey));

    public string Schedule(string tenantKey) => Path.Combine(LocalData, "Schedules", SafeName(tenantKey) + ".json");
    public string LicensePrices(string tenantKey) =>
        Path.Combine(LocalData, "LicensePrices", SafeName(tenantKey) + ".json");

    /// <summary>The customer list, next to settings.json.</summary>
    public string Profiles => Path.Combine(RoamingData, "profiles.json");

    /// <summary>
    /// Folders for one customer. Each customer gets its own change log, templates and sign-in cache under Profiles\&lt;id&gt;.
    /// The settings.json tenant and the Fabrikam demo keep the top folders, so data from before profiles stays where it was.
    /// </summary>
    public WinAdmPaths For(ConnectionProfile profile) =>
        profile.Id is ProfileSeeder.SettingsProfileId or DemoProfiles.FabrikamId
            ? this
            : new(Path.Combine(LocalData, "Profiles", SafeName(profile.Id)), Path.Combine(RoamingData, "Profiles", SafeName(profile.Id)));

    private static string SafeName(string name) =>
        string.Concat(name.Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c));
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
            AddLive(services, settings, paths, parentWindow);
        }
        else
        {
            AddDemo(services, paths, DemoCompany.Find(settings.DemoCompany));
        }

        AddAutomation(services, settings, paths);

        // Demo changes go to their own file so they never mix with changes made in a real tenant.
        var auditFile = settings.Mode == ConnectionMode.Live ? "audit.db" : "audit-demo.db";
        services.AddSingleton<IAuditLog>(_ => new SqliteAuditLog(Path.Combine(paths.LocalData, auditFile)));
        services.AddSingleton<OperationRunner>();

        // The role picker exists only in demo mode; in live mode the role comes from the settings and group membership.
        services.AddSingleton(new AccessViewModel(settings.Roles, canSwitchRole: settings.Mode == ConnectionMode.Demo));
        services.AddSingleton(sp => new MainViewModel(
            sp.GetRequiredService<IAuthenticator>(), sp.GetRequiredService<IDirectoryProvider>(), sp.GetService<QuickActionsViewModel>(), sp.GetRequiredService<AccessViewModel>()));
        services.AddTransient<TemplatesViewModel>();
        services.AddTransient<AuditLogViewModel>();

        // Intune devices: the list, BitLocker keys, LAPS and remote actions (sync, lock, retire, wipe).
        // The window hides remote actions when no IDeviceActions is registered.
        services.AddSingleton(sp => new DevicesViewModelFactory(
            sp.GetRequiredService<IDeviceInventory>(),
            sp.GetRequiredService<OperationRunner>(),
            sp.GetRequiredService<IOperationDialogs>(),
            sp.GetRequiredService<ITypedConfirmation>(),
            sp.GetRequiredService<TimeProvider>(),
            sp.GetService<IDeviceActions>(),
            sp.GetRequiredService<AccessViewModel>()));

        AddReports(services, settings, paths);
        return services;
    }

    /// <summary>
    /// Custom scripts and scheduled actions, kept per tenant on this machine. Demo mode never starts PowerShell.
    /// Scheduling needs a directory writer, so it is only registered where one is.
    /// </summary>
    private static void AddAutomation(IServiceCollection services, WinAdmSettings settings, WinAdmPaths paths)
    {
        var demo = settings.Mode != ConnectionMode.Live;
        var tenantKey = demo ? "demo" : settings.Entra.TenantId;
        services.AddSingleton<IScriptStore>(_ =>
        {
            var store = new JsonScriptStore(paths.Scripts(tenantKey));
            if (demo)
            {
                Task.Run(() => DemoScripts.SeedAsync(store)).GetAwaiter().GetResult();
            }

            return store;
        });
        services.AddSingleton<IScriptHost>(_ => demo ? new DemoScriptHost() : new PowerShellScriptHost());
        services.AddSingleton<IScheduleStore>(_ => new JsonScheduleStore(paths.Schedule(tenantKey)));
        services.AddTransient<ScriptsViewModel>();

        if (services.Any(d => d.ServiceType == typeof(IDirectoryWriter)))
        {
            services.AddSingleton(sp => new ScheduledActionRunner(
                sp.GetRequiredService<IScheduleStore>(),
                sp.GetRequiredService<IDirectoryProvider>(),
                sp.GetRequiredService<IDirectoryWriter>(),
                sp.GetRequiredService<OperationRunner>(),
                sp.GetRequiredService<TimeProvider>(),
                sp.GetRequiredService<IScriptStore>(),
                sp.GetRequiredService<IScriptHost>()));
            services.AddSingleton(sp => new ScheduleMonitor(sp.GetRequiredService<ScheduledActionRunner>()));
            services.AddSingleton<ScheduledActionsViewModel>();
            services.AddSingleton(sp => new ScheduleActionViewModelFactory(
                sp.GetRequiredService<IScheduleStore>(),
                sp.GetRequiredService<OperationRunner>(),
                sp.GetRequiredService<TimeProvider>(),
                sp.GetRequiredService<IScriptStore>(),
                sp.GetRequiredService<IScriptHost>()));
        }
    }

    /// <summary>Security overview and license optimization. Read-only, so they exist in both modes.</summary>
    private static void AddReports(IServiceCollection services, WinAdmSettings settings, WinAdmPaths paths)
    {
        if (settings.Mode == ConnectionMode.Live)
        {
            services.AddSingleton<GraphReportSource>();
        }
        else
        {
            services.AddSingleton(sp => new DemoReportSource(sp.GetRequiredService<DemoData>()));
        }

        services.AddSingleton<ISecurityReportSource>(sp => settings.Mode == ConnectionMode.Live
            ? sp.GetRequiredService<GraphReportSource>() : sp.GetRequiredService<DemoReportSource>());
        services.AddSingleton<ILicenseReportSource>(sp => settings.Mode == ConnectionMode.Live
            ? sp.GetRequiredService<GraphReportSource>() : sp.GetRequiredService<DemoReportSource>());

        // Prices differ per agreement, so each tenant keeps its own price list.
        var tenantKey = settings.Mode == ConnectionMode.Live ? settings.Entra.TenantId : "demo";
        services.AddSingleton(new JsonLicensePriceStore(paths.LicensePrices(tenantKey)));
        services.AddTransient<SecurityOverviewViewModel>();
        services.AddTransient<LicenseOptimizationViewModel>();
    }

    private static void AddDemo(IServiceCollection services, WinAdmPaths paths, DemoCompany company)
    {
        services.AddSingleton(company);
        services.AddSingleton(_ => new DemoData(company));
        services.AddSingleton<IAuthenticator>(_ => new DemoAuthenticator(company));
        services.AddSingleton<IDirectoryProvider>(sp => new DemoDirectoryProvider(sp.GetRequiredService<DemoData>()));

        // Onboarding templates are kept per tenant, since they name its groups and licenses.
        services.AddSingleton<ITemplateStore>(_ =>
        {
            var store = new JsonTemplateStore(paths.Templates("demo"));
            Task.Run(() => DemoTemplates.SeedAsync(store, company)).GetAwaiter().GetResult();
            return store;
        });
        services.AddSingleton<IOnboardingCatalog, DemoOnboardingCatalog>();
        services.AddSingleton<DemoDeviceManagement>();
        services.AddSingleton<IDeviceInventory>(sp => sp.GetRequiredService<DemoDeviceManagement>());
        services.AddSingleton<IDeviceActions>(sp => sp.GetRequiredService<DemoDeviceManagement>());

        services.AddSingleton<IDirectoryWriter>(sp => new DemoDirectoryWriter(sp.GetRequiredService<DemoData>(), sp.GetRequiredService<TimeProvider>()));
        AddWriteFeatures(services, company.LeaversOu);
    }

    /// <summary>Everything that changes the directory. Needs an <see cref="IDirectoryWriter"/>.</summary>
    private static void AddWriteFeatures(IServiceCollection services, string? leaversOu)
    {
        services.AddSingleton<QuickActionsViewModel>();
        services.AddSingleton(new OffboardingDefaults(leaversOu));
        services.AddSingleton<OffboardingViewModelFactory>();
        services.AddSingleton<Func<Session, NewUserWizardViewModel>>(sp => session => new NewUserWizardViewModel(
            sp.GetRequiredService<ITemplateStore>(),
            sp.GetRequiredService<IDirectoryProvider>(),
            sp.GetRequiredService<IDirectoryWriter>(),
            sp.GetRequiredService<OperationRunner>(),
            session,
            scripts: sp.GetRequiredService<IScriptStore>(),
            scriptHost: sp.GetRequiredService<IScriptHost>()));
        services.AddSingleton<Func<Session, HrImportViewModel>>(sp => session => new HrImportViewModel(
            sp.GetRequiredService<ITemplateStore>(),
            sp.GetRequiredService<IDirectoryProvider>(),
            sp.GetRequiredService<IDirectoryWriter>(),
            sp.GetRequiredService<OperationRunner>(),
            session));
    }

    private static void AddLive(IServiceCollection services, WinAdmSettings settings, WinAdmPaths paths, Func<IntPtr>? parentWindow)
    {
        var entra = settings.Entra;
        var ad = settings.ActiveDirectory;
        services.AddSingleton<IEntraTokenSource>(_ =>
            MsalTokenSource.Create(entra, parentWindow, Path.Combine(paths.RoamingData, "cache")));
        services.AddSingleton(sp => GraphAccessTokenProvider.CreateClient(sp.GetRequiredService<IEntraTokenSource>()));
        services.AddSingleton<IAuthenticator, LiveAuthenticator>();
        services.AddSingleton<IDirectoryProvider>(sp => new GraphDirectoryProvider(
            sp.GetRequiredService<Microsoft.Graph.GraphServiceClient>(), sp.GetService<IOnPremisesDirectory>()));

        // AD is only contacted when a change or lockout check touches an object synced from AD.
        if (ad.Enabled)
        {
            services.AddSingleton<IOnPremisesDirectory>(sp => new ActiveDirectoryWriter(
                () => LdapSession.Connect(ad.Server, ad.UseLdaps), sp.GetRequiredService<TimeProvider>()));
        }

        services.AddSingleton<IDirectoryWriter>(sp => new GraphDirectoryWriter(
            sp.GetRequiredService<Microsoft.Graph.GraphServiceClient>(), sp.GetService<IOnPremisesDirectory>()));
        services.AddSingleton<GraphDeviceManagement>();
        services.AddSingleton<IDeviceInventory>(sp => sp.GetRequiredService<GraphDeviceManagement>());
        services.AddSingleton<IDeviceActions>(sp => sp.GetRequiredService<GraphDeviceManagement>());
        AddWriteFeatures(services, string.IsNullOrWhiteSpace(ad.LeaversOu) ? null : ad.LeaversOu.Trim());

        // Until the live catalog exists, the template editor offers groups only; OUs, licenses and domains are typed in.
        services.AddSingleton<ITemplateStore>(new JsonTemplateStore(paths.Templates(entra.TenantId)));
        services.AddSingleton<IOnboardingCatalog, EmptyOnboardingCatalog>();
    }
}
