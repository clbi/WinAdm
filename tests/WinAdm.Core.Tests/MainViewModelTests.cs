using WinAdm.Core.Model;
using WinAdm.Demo;
using WinAdm.Presentation.ViewModels;

namespace WinAdm.Core.Tests;

public class MainViewModelTests
{
    private static MainViewModel Create() => new(new DemoAuthenticator(), new DemoDirectoryProvider(new DemoData(), TimeSpan.Zero));

    [Fact]
    public async Task Sign_in_loads_directory_and_enables_search()
    {
        var vm = Create();
        Assert.False(vm.IsSignedIn);

        await vm.SignInCommand.ExecuteAsync(null);
        vm.Query = "finance";

        Assert.True(vm.IsSignedIn);
        Assert.Contains("Fabrikam", vm.ConnectionText);
        Assert.NotEmpty(vm.Results);
    }

    [Fact]
    public async Task Selecting_a_user_loads_the_card()
    {
        var vm = Create();
        await vm.SignInCommand.ExecuteAsync(null);
        vm.Query = "andersson";

        vm.SelectedResult = vm.Results.First(r => r.Object is UserSummary);
        await vm.PendingDetails!;

        Assert.NotNull(vm.SelectedUser);
        Assert.Equal(vm.SelectedResult.Title, vm.SelectedUser!.DisplayName);
        Assert.NotEmpty(vm.SelectedUser.Groups);
    }

    [Fact]
    public async Task Sign_out_clears_everything()
    {
        var vm = Create();
        await vm.SignInCommand.ExecuteAsync(null);
        vm.Query = "anna";

        await vm.SignOutCommand.ExecuteAsync(null);

        Assert.False(vm.IsSignedIn);
        Assert.Empty(vm.Results);
        Assert.Null(vm.SelectedUser);
    }

    [Fact]
    public async Task Reload_shows_a_user_created_elsewhere()
    {
        var data = new DemoData();
        var vm = new MainViewModel(new DemoAuthenticator(), new DemoDirectoryProvider(data, TimeSpan.Zero));
        await vm.SignInCommand.ExecuteAsync(null);
        var id = await new DemoDirectoryWriter(data, TimeProvider.System).CreateUserAsync(new WinAdm.Core.Abstractions.NewUser(
            "Zed Zulu", "Zed", "Zulu", "zed.zulu@fabrikam.example", null, null, null, null, null, null, "Passw0rd!x", true, DirectorySource.EntraId, null));

        await vm.ReloadDirectoryAsync(id);
        await vm.PendingDetails!;

        Assert.Equal("zed.zulu@fabrikam.example", vm.Query);
        Assert.Equal("Zed Zulu", vm.SelectedUser?.DisplayName);
    }
}
