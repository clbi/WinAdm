using Microsoft.Extensions.DependencyInjection;
using WinAdm.Composition;
using WinAdm.Core.Abstractions;
using WinAdm.Core.Configuration;
using WinAdm.Core.Devices;
using WinAdm.Presentation.Dialogs;
using WinAdm.Presentation.ViewModels;
using WinAdm.Presentation.ViewModels.Devices;
using WinAdm.Presentation.ViewModels.Onboarding;

namespace WinAdm.Core.Tests;

/// <summary>
/// Builds the same container as App.OnStartup (minus WPF windows) in both modes and resolves everything
/// MainWindow and its child windows ask for, so a missing registration fails here instead of at start-up.
/// </summary>
public sealed class CompositionTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "winadm-composition-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, recursive: true);
        }
    }

    private ServiceProvider Build(WinAdmSettings settings)
    {
        var services = new ServiceCollection();
        services.AddWinAdm(settings, new WinAdmPaths(Path.Combine(_root, "local"), Path.Combine(_root, "roaming")));
        services.AddSingleton<IOperationDialogs, NoDialogs>();
        services.AddSingleton<ITypedConfirmation, NoDialogs>();
        return services.BuildServiceProvider(new ServiceProviderOptions { ValidateOnBuild = true, ValidateScopes = true });
    }

    private static WinAdmSettings Live() => new()
    {
        Mode = ConnectionMode.Live,
        Entra = new EntraSettings { ClientId = "aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee", TenantId = "contoso.onmicrosoft.com", UseBroker = false },
    };

    [Fact]
    public void Demo_mode_resolves_main_window_dependencies_with_write_features()
    {
        using var sp = Build(new WinAdmSettings());

        var main = sp.GetRequiredService<MainViewModel>();
        Assert.True(main.CanWrite);
        Assert.Equal("Sign in (demo)", main.SignInLabel);
        Assert.NotNull(sp.GetService<OffboardingViewModelFactory>());
        Assert.NotNull(sp.GetService<Func<Session, NewUserWizardViewModel>>());
        Assert.NotNull(sp.GetService<IDirectoryWriter>());
        Assert.NotNull(sp.GetService<IDeviceActions>());
        sp.GetRequiredService<DevicesViewModelFactory>();
        sp.GetRequiredService<TemplatesViewModel>();
        sp.GetRequiredService<AuditLogViewModel>();
    }

    [Fact]
    public void Live_mode_resolves_main_window_dependencies_read_only()
    {
        using var sp = Build(Live());

        var main = sp.GetRequiredService<MainViewModel>();
        Assert.Equal(ConnectionMode.Live, sp.GetRequiredService<IAuthenticator>().Mode);
        Assert.False(main.CanWrite);
        Assert.Null(main.QuickActions);
        Assert.Equal("Sign in", main.SignInLabel);
        Assert.Null(sp.GetService<IDirectoryWriter>());
        Assert.Null(sp.GetService<OffboardingViewModelFactory>());
        Assert.Null(sp.GetService<Func<Session, NewUserWizardViewModel>>());
        Assert.Null(sp.GetService<IDeviceActions>());
        Assert.IsType<WinAdm.Graph.GraphDeviceManagement>(sp.GetRequiredService<IDeviceInventory>());
        sp.GetRequiredService<DevicesViewModelFactory>();
        sp.GetRequiredService<TemplatesViewModel>();
        sp.GetRequiredService<AuditLogViewModel>();
    }

    [Fact]
    public void Demo_and_live_keep_separate_change_logs()
    {
        using var demo = Build(new WinAdmSettings());
        using var live = Build(Live());

        var demoLog = Assert.IsType<WinAdm.Storage.SqliteAuditLog>(demo.GetRequiredService<IAuditLog>());
        var liveLog = Assert.IsType<WinAdm.Storage.SqliteAuditLog>(live.GetRequiredService<IAuditLog>());

        Assert.EndsWith("audit-demo.db", demoLog.Path);
        Assert.EndsWith("audit.db", liveLog.Path);
        Assert.StartsWith(_root, liveLog.Path);
    }

    private sealed class NoDialogs : IOperationDialogs, ITypedConfirmation
    {
        public Task<bool> ConfirmTypedAsync(string title, IReadOnlyList<PlannedChange> changes, string mustType) => Task.FromResult(false);

        public Task<bool> ConfirmAsync(string title, IReadOnlyList<PlannedChange> changes) => Task.FromResult(false);

        public Task ShowResultAsync(string title, string message, bool succeeded, string? secret = null) => Task.CompletedTask;
    }
}
