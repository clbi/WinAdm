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
}
