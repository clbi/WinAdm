using Microsoft.Extensions.DependencyInjection;
using WinAdm.Composition;
using WinAdm.Core.Abstractions;
using WinAdm.Core.Onboarding;
using WinAdm.Core.Profiles;
using WinAdm.Demo;
using WinAdm.Presentation.Dialogs;
using WinAdm.Presentation.ViewModels;
using WinAdm.Presentation.ViewModels.Onboarding;

namespace WinAdm.Core.Tests.Customers;

/// <summary>The containers behind the customer menu: one per customer, kept while open, rebuilt after an edit.</summary>
public sealed class CustomerWorkspacesTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "winadm-workspaces-" + Guid.NewGuid().ToString("N"));
    private readonly CustomerWorkspaces _workspaces;

    public CustomerWorkspacesTests()
    {
        _workspaces = new CustomerWorkspaces(
            new WinAdmPaths(Path.Combine(_root, "local"), Path.Combine(_root, "roaming")),
            (services, _) =>
            {
                services.AddSingleton<IOperationDialogs, NoDialogs>();
                services.AddSingleton<ITypedConfirmation, NoDialogs>();
            });
    }

    public void Dispose()
    {
        _workspaces.Dispose();
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, recursive: true);
        }
    }

    private static ConnectionProfile Demo(string key) => DemoProfiles.All.Single(p => p.DemoCompany == key);

    [Fact]
    public async Task Each_demo_customer_signs_in_to_its_own_company()
    {
        var fabrikam = _workspaces.Get(Demo("fabrikam")).GetRequiredService<MainViewModel>();
        var northwind = _workspaces.Get(Demo("northwind")).GetRequiredService<MainViewModel>();
        _workspaces.Get(Demo("fabrikam")).GetRequiredService<WinAdm.Presentation.ViewModels.Devices.DevicesViewModelFactory>();

        await fabrikam.SignInCommand.ExecuteAsync(null);
        await northwind.SignInCommand.ExecuteAsync(null);

        Assert.Equal("Fabrikam (demo)", fabrikam.Session!.TenantName);
        Assert.Equal("Northwind Traders (demo)", northwind.Session!.TenantName);
        Assert.Equal("ad.northwind.example", northwind.Session.ForestName);
        northwind.Query = "northwind.example";
        Assert.NotEmpty(northwind.Results);
        fabrikam.Query = "northwind.example";
        Assert.Empty(fabrikam.Results);
    }

    [Fact]
    public async Task Switching_back_reuses_the_signed_in_workspace()
    {
        var first = _workspaces.Get(Demo("northwind"), out var created);
        Assert.True(created);
        var main = first.GetRequiredService<MainViewModel>();
        await main.SignInCommand.ExecuteAsync(null);

        _workspaces.Get(Demo("fabrikam"));
        var again = _workspaces.Get(Demo("northwind"), out created);

        Assert.False(created);
        Assert.Same(first, again);
        Assert.True(again.GetRequiredService<MainViewModel>().IsSignedIn);
    }

    [Fact]
    public void Editing_a_customer_builds_a_new_workspace()
    {
        var before = _workspaces.Get(Demo("northwind"));
        var after = _workspaces.Get(Demo("northwind") with { Name = "Northwind (renamed)" }, out var created);

        Assert.True(created);
        Assert.NotSame(before, after);
        Assert.Throws<ObjectDisposedException>(() => before.GetRequiredService<MainViewModel>());
    }

    [Fact]
    public void Live_customer_keeps_templates_in_its_own_folder()
    {
        var profile = new ConnectionProfile
        {
            Id = "contoso",
            Name = "Contoso",
            Mode = ConnectionMode.Live,
            ClientId = "aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee",
            TenantId = "contoso.onmicrosoft.com",
            UseBroker = false,
        };

        var services = _workspaces.Get(profile);

        services.GetRequiredService<MainViewModel>();
        Assert.Same(profile, services.GetRequiredService<ConnectionProfile>());
        var store = Assert.IsType<JsonTemplateStore>(services.GetRequiredService<ITemplateStore>());
        Assert.StartsWith(Path.Combine(_root, "local", "Profiles", "contoso"), store.Directory);
    }

    [Fact]
    public void Northwind_offboarding_moves_leavers_to_its_own_forest()
    {
        var services = _workspaces.Get(Demo("northwind"));

        Assert.Equal(DemoCompany.Northwind.LeaversOu, services.GetRequiredService<OffboardingDefaults>().LeaversOu);
        Assert.Contains("DC=northwind", DemoCompany.Northwind.LeaversOu);
    }

    [Fact]
    public void A_customer_that_cannot_connect_is_refused_with_the_reason()
    {
        var broken = new ConnectionProfile { Id = "b", Name = "Broken", Mode = ConnectionMode.Live, TenantId = "contoso.com" };

        var ex = Assert.Throws<InvalidOperationException>(() => _workspaces.Get(broken));
        Assert.Contains("ClientId", ex.Message);
        Assert.Empty(_workspaces.OpenIds);
    }

    [Fact]
    public void Close_disposes_the_workspace()
    {
        var services = _workspaces.Get(Demo("fabrikam"));

        _workspaces.Close(DemoProfiles.FabrikamId);

        Assert.Empty(_workspaces.OpenIds);
        Assert.Throws<ObjectDisposedException>(() => services.GetRequiredService<MainViewModel>());
    }

    private sealed class NoDialogs : IOperationDialogs, ITypedConfirmation
    {
        public Task<bool> ConfirmTypedAsync(string title, IReadOnlyList<PlannedChange> changes, string mustType) => Task.FromResult(false);

        public Task<bool> ConfirmAsync(string title, IReadOnlyList<PlannedChange> changes) => Task.FromResult(false);

        public Task ShowResultAsync(string title, string message, bool succeeded, string? secret = null) => Task.CompletedTask;
    }
}
