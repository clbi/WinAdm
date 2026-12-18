using WinAdm.Composition;
using WinAdm.Core.Abstractions;
using WinAdm.Core.Profiles;
using WinAdm.Presentation.ViewModels.Customers;

namespace WinAdm.Core.Tests.Customers;

public sealed class CustomerSwitcherViewModelTests
{
    private static readonly ConnectionProfile Fabrikam = DemoProfiles.All[0];
    private static readonly ConnectionProfile Northwind = DemoProfiles.All[1];

    private static readonly ConnectionProfile Contoso = new()
    {
        Id = "contoso",
        Name = "Contoso",
        Mode = ConnectionMode.Live,
        ClientId = "aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee",
        TenantId = "contoso.com",
    };

    private readonly FakeWorkspaceHost _host = new();

    private static ProfileList Seed() => new([Fabrikam, Northwind], Fabrikam.Id);

    [Fact]
    public async Task First_start_seeds_the_list_and_opens_the_first_customer()
    {
        var store = new MemoryProfileStore();
        var vm = new CustomerSwitcherViewModel(store, _host);

        await vm.InitializeAsync(Seed);

        Assert.Equal([Fabrikam, Northwind], vm.Profiles);
        Assert.Equal(Fabrikam, vm.Active);
        Assert.Equal([Fabrikam.Id], _host.Activated);
        Assert.Equal(Fabrikam.Id, store.Saved.LastUsedId);
    }

    [Fact]
    public async Task Later_starts_open_the_customer_used_last_and_ignore_the_seed()
    {
        var store = new MemoryProfileStore(new ProfileList([Fabrikam, Contoso], Contoso.Id));
        var vm = new CustomerSwitcherViewModel(store, _host);

        await vm.InitializeAsync(() => throw new InvalidOperationException("must not seed"));

        Assert.Equal(Contoso, vm.Active);
    }

    [Fact]
    public async Task Picking_a_customer_in_the_menu_switches_and_remembers_it()
    {
        var store = new MemoryProfileStore();
        var vm = new CustomerSwitcherViewModel(store, _host);
        await vm.InitializeAsync(Seed);

        vm.SelectedProfile = Northwind;
        await Task.Yield();

        Assert.Equal(Northwind, vm.Active);
        Assert.Equal(Northwind, vm.SelectedProfile);
        Assert.Equal([Fabrikam.Id, Northwind.Id], _host.Activated);
        Assert.Equal(Northwind.Id, store.Saved.LastUsedId);
    }

    [Fact]
    public async Task A_customer_that_fails_to_open_leaves_the_current_one_and_shows_why()
    {
        var vm = new CustomerSwitcherViewModel(new MemoryProfileStore(), _host);
        await vm.InitializeAsync(Seed);
        _host.Broken.Add(Northwind.Id);
        var changed = new List<string?>();
        vm.PropertyChanged += (_, e) => changed.Add(e.PropertyName);

        Assert.False(await vm.SwitchToAsync(Northwind));

        Assert.Equal(Fabrikam, vm.Active);
        Assert.Equal(Fabrikam, vm.SelectedProfile);
        Assert.Contains("broken", vm.ErrorText);
        Assert.Contains(nameof(vm.SelectedProfile), changed);
    }

    [Fact]
    public async Task Start_falls_back_when_the_last_customer_cannot_be_opened()
    {
        _host.Broken.Add(Contoso.Id);
        var vm = new CustomerSwitcherViewModel(new MemoryProfileStore(new ProfileList([Contoso, Northwind], Contoso.Id)), _host);

        await vm.InitializeAsync(Seed);

        Assert.Equal(Northwind, vm.Active);
    }

    [Fact]
    public async Task Editing_the_open_customer_reopens_it_with_the_new_settings()
    {
        var store = new MemoryProfileStore();
        var vm = new CustomerSwitcherViewModel(store, _host);
        await vm.InitializeAsync(Seed);
        var renamed = Fabrikam with { Name = "Fabrikam HQ" };

        await vm.SaveProfileAsync(renamed);

        Assert.Equal([Fabrikam.Id], _host.Closed);
        Assert.Equal(renamed, vm.Active);
        Assert.Equal(renamed, store.Saved.Profiles[0]);
        Assert.Equal(2, _host.Activated.Count);
    }

    [Fact]
    public async Task Adding_a_customer_saves_it_without_switching()
    {
        var store = new MemoryProfileStore();
        var vm = new CustomerSwitcherViewModel(store, _host);
        await vm.InitializeAsync(Seed);

        await vm.SaveProfileAsync(Contoso);

        Assert.Contains(Contoso, store.Saved.Profiles);
        Assert.Equal(Fabrikam, vm.Active);
        Assert.Empty(_host.Closed);
    }

    [Fact]
    public async Task Removing_the_open_customer_switches_to_another_and_the_last_one_stays()
    {
        var store = new MemoryProfileStore();
        var vm = new CustomerSwitcherViewModel(store, _host);
        await vm.InitializeAsync(Seed);

        Assert.True(await vm.RemoveProfileAsync(Fabrikam));

        Assert.Equal(Northwind, vm.Active);
        Assert.Equal([Fabrikam.Id], _host.Closed);
        Assert.Equal([Northwind], store.Saved.Profiles);
        Assert.False(await vm.RemoveProfileAsync(Northwind));
        Assert.Single(vm.Profiles);
    }
}
