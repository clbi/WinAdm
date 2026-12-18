using WinAdm.Core.Abstractions;
using WinAdm.Core.Configuration;
using WinAdm.Core.Model;
using WinAdm.Core.Roles;
using WinAdm.Demo;
using WinAdm.Presentation.Dialogs;
using WinAdm.Presentation.ViewModels;

namespace WinAdm.Core.Tests;

public class RolePolicyTests
{
    [Fact]
    public void Admin_can_do_everything()
    {
        Assert.All(Enum.GetValues<AppPermission>(), p => Assert.True(RolePolicy.Allows(AppRole.Admin, p)));
    }

    [Fact]
    public void Service_desk_can_reset_unlock_and_sign_out_but_not_change_access()
    {
        Assert.Equal(
            [AppPermission.ResetPassword, AppPermission.UnlockAccount, AppPermission.RevokeSessions, AppPermission.SyncDevice, AppPermission.LockDevice, AppPermission.ViewBitLockerKey],
            RolePolicy.PermissionsOf(AppRole.ServiceDesk));
    }

    [Fact]
    public void Reader_can_change_nothing()
    {
        Assert.Empty(RolePolicy.PermissionsOf(AppRole.Reader));
    }

    [Fact]
    public void Without_group_lists_the_default_role_applies()
    {
        Assert.Equal(AppRole.ServiceDesk, RoleResolver.Resolve(new RoleSettings { Default = AppRole.ServiceDesk }, ["anything"]));
        Assert.Equal(AppRole.Admin, RoleResolver.Resolve(new RoleSettings(), []));
    }

    [Theory]
    [InlineData(new[] { "IT Admins" }, AppRole.Admin)]
    [InlineData(new[] { "it admins", "Helpdesk" }, AppRole.Admin)]
    [InlineData(new[] { "Helpdesk" }, AppRole.ServiceDesk)]
    [InlineData(new[] { "0f1e2d3c-0000-0000-0000-000000000001" }, AppRole.ServiceDesk)]
    [InlineData(new[] { "Auditors" }, AppRole.Reader)]
    [InlineData(new[] { "Sales" }, AppRole.Reader)]
    public void Group_lists_give_the_highest_matching_role_and_reader_otherwise(string[] groups, AppRole expected)
    {
        var settings = new RoleSettings
        {
            AdminGroups = ["IT Admins"],
            ServiceDeskGroups = ["Helpdesk", "0f1e2d3c-0000-0000-0000-000000000001"],
            ReaderGroups = ["Auditors"],
        };

        Assert.Equal(expected, RoleResolver.Resolve(settings, groups));
    }

    [Fact]
    public void Roles_section_defaults_to_admin_without_groups()
    {
        var settings = new WinAdmSettings();
        Assert.Equal(AppRole.Admin, settings.Roles.Default);
        Assert.False(settings.Roles.UsesGroups);
    }
}

public class RoleViewModelTests
{
    private sealed class NoDialogs : IOperationDialogs
    {
        public List<(string Message, bool Succeeded)> Results { get; } = [];

        public Task<bool> ConfirmAsync(string title, IReadOnlyList<PlannedChange> changes) => Task.FromResult(true);

        public Task ShowResultAsync(string title, string message, bool succeeded, string? secret = null)
        {
            Results.Add((message, succeeded));
            return Task.CompletedTask;
        }
    }

    /// <summary>Signs in as a real demo user, so their groups decide the role.</summary>
    private sealed class SignInAs(UserSummary user) : IAuthenticator
    {
        public ConnectionMode Mode => ConnectionMode.Live;

        public Task<Session> SignInAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(new Session(user.UserPrincipalName, user.DisplayName, DemoData.TenantName, null, ConnectionMode.Live));

        public Task SignOutAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
    }

    private readonly DemoData _data = new();
    private readonly NoDialogs _dialogs = new();
    private readonly InMemoryAuditLog _log = new();

    private MainViewModel Create(AccessViewModel access, IAuthenticator? authenticator = null)
    {
        var actions = new QuickActionsViewModel(
            new DemoDirectoryWriter(_data, TimeProvider.System), new OperationRunner(_log, TimeProvider.System), _dialogs, access);
        return new MainViewModel(authenticator ?? new DemoAuthenticator(), new DemoDirectoryProvider(_data, TimeSpan.Zero), actions);
    }

    private async Task SelectEnabledUserAsync(MainViewModel main)
    {
        await main.SignInCommand.ExecuteAsync(null);
        var user = _data.Users.First(u => u.Enabled);
        main.Query = user.UserPrincipalName;
        main.SelectedResult = main.Results.First(r => r.Object.Id == user.Id);
        await main.PendingDetails!;
    }

    [Fact]
    public async Task Admin_sees_every_action()
    {
        var main = Create(new AccessViewModel(new RoleSettings { Default = AppRole.Admin }));
        await SelectEnabledUserAsync(main);
        var actions = main.QuickActions!;

        Assert.True(main.CanCreateUsers && main.CanOffboard && main.CanEditTemplates && main.CanManageScripts && main.CanSchedule);
        Assert.True(actions.ShowResetPassword && actions.ShowToggleEnabled && actions.ShowRevokeSessions && actions.ShowGroupMembership);
        Assert.True(actions.ToggleEnabledCommand.CanExecute(null));
    }

    [Fact]
    public async Task Service_desk_sees_only_password_unlock_and_sign_out()
    {
        var main = Create(new AccessViewModel(new RoleSettings { Default = AppRole.ServiceDesk }));
        await SelectEnabledUserAsync(main);
        var actions = main.QuickActions!;

        Assert.False(main.CanCreateUsers);
        Assert.False(main.CanOffboard);
        Assert.False(main.CanEditTemplates);
        Assert.False(main.CanManageScripts);
        Assert.False(main.CanSchedule);
        Assert.True(actions.ShowActionBar);
        Assert.True(actions.ShowResetPassword);
        Assert.True(actions.ShowRevokeSessions);
        Assert.False(actions.ShowToggleEnabled);
        Assert.False(actions.ShowGroupMembership);
        Assert.True(actions.ResetPasswordCommand.CanExecute(null));
        Assert.False(actions.ToggleEnabledCommand.CanExecute(null));
        Assert.False(actions.RemoveFromGroupCommand.CanExecute(null));
        Assert.Contains("Service desk", main.StatusText);
    }

    [Fact]
    public async Task Service_desk_can_still_reset_a_password()
    {
        var main = Create(new AccessViewModel(new RoleSettings { Default = AppRole.ServiceDesk }));
        await SelectEnabledUserAsync(main);

        await main.QuickActions!.ResetPasswordCommand.ExecuteAsync(null);

        Assert.True(_dialogs.Results.Single().Succeeded);
        Assert.Single(await _log.ReadAsync());
    }

    [Fact]
    public async Task Reader_gets_no_action_bar_and_cannot_run_actions()
    {
        var main = Create(new AccessViewModel(new RoleSettings { Default = AppRole.Reader }));
        await SelectEnabledUserAsync(main);
        var actions = main.QuickActions!;

        Assert.NotNull(main.SelectedUser);
        Assert.False(actions.ShowActionBar);
        Assert.False(actions.ResetPasswordCommand.CanExecute(null));
        Assert.False(main.CanCreateUsers || main.CanOffboard || main.CanEditTemplates || main.CanManageScripts || main.CanSchedule);
    }

    [Fact]
    public async Task Switching_role_disables_commands_right_away()
    {
        var access = new AccessViewModel(new RoleSettings { Default = AppRole.Admin }, canSwitchRole: true);
        var main = Create(access);
        await SelectEnabledUserAsync(main);
        var toggle = main.QuickActions!.ToggleEnabledCommand;
        var raised = false;
        toggle.CanExecuteChanged += (_, _) => raised = true;

        access.Role = AppRole.ServiceDesk;

        Assert.True(raised);
        Assert.False(toggle.CanExecute(null));
        Assert.Empty(await _log.ReadAsync());
    }

    [Fact]
    public async Task Demo_role_picker_updates_buttons()
    {
        var access = new AccessViewModel(new RoleSettings(), canSwitchRole: true);
        var main = Create(access);
        await SelectEnabledUserAsync(main);
        var changed = new List<string?>();
        main.PropertyChanged += (_, e) => changed.Add(e.PropertyName);
        main.QuickActions!.PropertyChanged += (_, e) => changed.Add(e.PropertyName);

        access.SelectedRoleOption = access.RoleOptions.Single(o => o.Role == AppRole.Reader);

        Assert.Equal(AppRole.Reader, access.Role);
        Assert.Equal("Reader", access.RoleName);
        Assert.Contains(nameof(MainViewModel.CanCreateUsers), changed);
        Assert.Contains(nameof(QuickActionsViewModel.ShowActionBar), changed);
        Assert.False(main.QuickActions.ShowActionBar);
    }

    [Fact]
    public void Role_cannot_be_switched_from_the_picker_outside_demo()
    {
        var access = new AccessViewModel(new RoleSettings { Default = AppRole.Reader }, canSwitchRole: false);

        access.SelectedRoleOption = access.RoleOptions.Single(o => o.Role == AppRole.Admin);

        Assert.Equal(AppRole.Reader, access.Role);
    }

    [Fact]
    public async Task Sign_in_takes_the_role_from_the_technicians_groups()
    {
        var tech = _data.Users.First(u => u.Enabled);
        var group = _data.GetDetails(tech.Id)!.Groups.First();
        var access = new AccessViewModel(new RoleSettings { ServiceDeskGroups = [group.DisplayName], AdminGroups = ["No such group"] });

        var main = Create(access, new SignInAs(tech));
        await main.SignInCommand.ExecuteAsync(null);

        Assert.Equal(AppRole.ServiceDesk, access.Role);
        Assert.False(main.CanOffboard);
    }

    [Fact]
    public async Task Sign_in_as_someone_in_no_configured_group_gives_reader()
    {
        var access = new AccessViewModel(new RoleSettings { AdminGroups = ["No such group"] });

        var main = Create(access);
        await main.SignInCommand.ExecuteAsync(null);

        Assert.Equal(AppRole.Reader, access.Role);
    }
}
