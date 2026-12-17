using WinAdm.Core.Abstractions;
using WinAdm.Core.Model;
using WinAdm.Demo;
using WinAdm.Presentation.Dialogs;
using WinAdm.Presentation.ViewModels;

namespace WinAdm.Core.Tests;

public class QuickActionsViewModelTests
{
    private sealed class FakeDialogs : IOperationDialogs
    {
        public bool Answer { get; set; } = true;

        public List<IReadOnlyList<PlannedChange>> Previews { get; } = [];

        public List<(string Message, bool Succeeded, string? Secret)> Results { get; } = [];

        public Task<bool> ConfirmAsync(string title, IReadOnlyList<PlannedChange> changes)
        {
            Previews.Add(changes);
            return Task.FromResult(Answer);
        }

        public Task ShowResultAsync(string title, string message, bool succeeded, string? secret = null)
        {
            Results.Add((message, succeeded, secret));
            return Task.CompletedTask;
        }
    }

    private readonly DemoData _data = new();
    private readonly FakeDialogs _dialogs = new();
    private readonly InMemoryAuditLog _log = new();
    private readonly MainViewModel _main;

    public QuickActionsViewModelTests()
    {
        var writer = new DemoDirectoryWriter(_data, TimeProvider.System);
        var actions = new QuickActionsViewModel(writer, new OperationRunner(_log, TimeProvider.System), _dialogs);
        _main = new MainViewModel(new DemoAuthenticator(), new DemoDirectoryProvider(_data, TimeSpan.Zero), actions);
    }

    private QuickActionsViewModel Actions => _main.QuickActions!;

    private async Task SelectAsync(Func<UserDetails, bool> predicate)
    {
        await _main.SignInCommand.ExecuteAsync(null);
        var user = _data.Users.Select(u => _data.GetDetails(u.Id)!).First(predicate);
        _main.Query = user.Summary.UserPrincipalName;
        _main.SelectedResult = _main.Results.First(r => r.Object.Id == user.Summary.Id);
        await _main.PendingDetails!;
    }

    [Fact]
    public async Task Disable_previews_confirms_applies_audits_and_refreshes_card()
    {
        await SelectAsync(d => d.Summary.Enabled);
        Assert.Equal("Disable account", Actions.ToggleEnabledLabel);

        await Actions.ToggleEnabledCommand.ExecuteAsync(null);

        Assert.Single(_dialogs.Previews);
        Assert.True(_dialogs.Results.Single().Succeeded);
        Assert.Single(await _log.ReadAsync());
        Assert.Contains("Disabled", _main.SelectedUser!.Badges);
        Assert.Equal("Enable account", Actions.ToggleEnabledLabel);
    }

    [Fact]
    public async Task Cancel_in_preview_changes_nothing()
    {
        await SelectAsync(d => d.Summary.Enabled);
        _dialogs.Answer = false;

        await Actions.ToggleEnabledCommand.ExecuteAsync(null);

        Assert.Empty(_dialogs.Results);
        Assert.Empty(await _log.ReadAsync());
        Assert.True(_main.SelectedUser!.Details.Summary.Enabled);
    }

    [Fact]
    public async Task Reset_password_shows_the_new_password_once()
    {
        await SelectAsync(d => d.Summary.Enabled);

        await Actions.ResetPasswordCommand.ExecuteAsync(null);

        var result = _dialogs.Results.Single();
        Assert.True(result.Succeeded);
        Assert.Equal(16, result.Secret!.Length);
    }

    [Fact]
    public async Task Blocked_action_explains_why_without_preview()
    {
        await SelectAsync(d => d.Summary.Source == DirectorySource.EntraId);

        await Actions.UnlockCommand.ExecuteAsync(null);

        Assert.Empty(_dialogs.Previews);
        Assert.False(_dialogs.Results.Single().Succeeded);
    }

    [Fact]
    public async Task Add_then_remove_group_updates_card_and_picker()
    {
        await SelectAsync(d => d.Summary.Source == DirectorySource.Hybrid && d.Groups.All(g => g.Id != "grp-vpn"));
        Actions.SelectedGroupToAdd = Actions.GroupsToAdd.Single(g => g.Id == "grp-vpn");

        await Actions.AddToGroupCommand.ExecuteAsync(null);

        Assert.Contains(_main.SelectedUser!.GroupItems, g => g.Group.Id == "grp-vpn");
        Assert.DoesNotContain(Actions.GroupsToAdd, g => g.Id == "grp-vpn");

        await Actions.RemoveFromGroupCommand.ExecuteAsync(_main.SelectedUser.GroupItems.Single(g => g.Group.Id == "grp-vpn").Group);

        Assert.DoesNotContain(_main.SelectedUser!.GroupItems, g => g.Group.Id == "grp-vpn");
        Assert.Equal(2, (await _log.ReadAsync()).Count);
    }

    [Fact]
    public async Task No_user_selected_disables_actions()
    {
        await _main.SignInCommand.ExecuteAsync(null);
        Assert.False(Actions.HasUser);
        Assert.False(Actions.ResetPasswordCommand.CanExecute(null));
    }
}
