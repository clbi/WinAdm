using WinAdm.Composition;
using WinAdm.Core.Abstractions;
using WinAdm.Core.Profiles;
using WinAdm.Presentation.ViewModels.Customers;

namespace WinAdm.Core.Tests.Customers;

public sealed class CustomersViewModelTests
{
    private readonly MemoryProfileStore _store = new();
    private readonly FakeWorkspaceHost _host = new();

    private async Task<CustomersViewModel> CreateAsync()
    {
        var switcher = new CustomerSwitcherViewModel(_store, _host);
        await switcher.InitializeAsync(() => new ProfileList(DemoProfiles.All, DemoProfiles.FabrikamId));
        return new CustomersViewModel(switcher, DemoProfiles.Companies);
    }

    [Fact]
    public async Task Opens_with_the_active_customer_in_the_editor()
    {
        var vm = await CreateAsync();

        Assert.Equal(DemoProfiles.FabrikamId, vm.Selected!.Id);
        Assert.Equal("Fabrikam (demo)", vm.Name);
        Assert.False(vm.IsLive);
        Assert.Equal("fabrikam", vm.DemoCompany);
    }

    [Fact]
    public async Task New_live_customer_is_saved_with_tenant_and_forest()
    {
        var vm = await CreateAsync();
        vm.NewCommand.Execute(null);
        vm.Name = "Contoso";
        vm.TenantId = " contoso.onmicrosoft.com ";
        vm.ClientId = "aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee";
        vm.ForestName = "corp.contoso.com";

        await vm.SaveCommand.ExecuteAsync(null);

        Assert.Null(vm.ErrorText);
        var saved = _store.Saved.Profiles.Single(p => p.Name == "Contoso");
        Assert.Equal(ConnectionMode.Live, saved.Mode);
        Assert.Equal("contoso.onmicrosoft.com", saved.TenantId);
        Assert.Equal("corp.contoso.com", saved.ForestName);
        Assert.Null(saved.DemoCompany);
        Assert.Equal(saved, vm.Selected);
        Assert.Equal("Edit Contoso", vm.EditorTitle);
    }

    [Fact]
    public async Task Incomplete_or_duplicate_customer_is_not_saved()
    {
        var vm = await CreateAsync();
        vm.NewCommand.Execute(null);
        vm.Name = "fabrikam (DEMO)";
        vm.TenantId = "contoso.com";

        await vm.SaveCommand.ExecuteAsync(null);

        Assert.Contains("ClientId", vm.ErrorText);
        Assert.Contains("already a customer", vm.ErrorText);
        Assert.Equal(2, _store.Saved.Profiles.Count);
    }

    [Fact]
    public async Task Editing_keeps_the_id_and_reopens_the_open_customer()
    {
        var vm = await CreateAsync();
        vm.Name = "Fabrikam showroom";

        await vm.SaveCommand.ExecuteAsync(null);

        Assert.Equal(DemoProfiles.FabrikamId, _store.Saved.LastUsedId);
        Assert.Equal("Fabrikam showroom", _store.Saved.Profiles[0].Name);
        Assert.Contains(DemoProfiles.FabrikamId, _host.Closed);
    }

    [Fact]
    public async Task Open_switches_and_remove_is_disabled_for_the_last_customer()
    {
        var vm = await CreateAsync();
        vm.Selected = vm.Switcher.Profiles[1];

        await vm.OpenCommand.ExecuteAsync(null);
        Assert.Equal(vm.Switcher.Profiles[1], vm.Switcher.Active);

        await vm.RemoveCommand.ExecuteAsync(null);
        Assert.Single(vm.Switcher.Profiles);
        Assert.False(vm.RemoveCommand.CanExecute(null));
    }
}
