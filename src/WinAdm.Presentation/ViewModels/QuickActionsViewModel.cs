using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using WinAdm.Core.Abstractions;
using WinAdm.Core.Model;
using WinAdm.Core.Operations;
using WinAdm.Core.Roles;
using WinAdm.Presentation.Dialogs;

namespace WinAdm.Presentation.ViewModels;

/// <summary>
/// One-click actions for the selected user. Every action shows a preview first,
/// runs through <see cref="OperationRunner"/> (so it is audited) and then reloads the user.
/// Which actions are offered depends on the technician's role (<see cref="Access"/>).
/// </summary>
public sealed partial class QuickActionsViewModel : ObservableObject
{
    private readonly IDirectoryWriter writer;
    private readonly OperationRunner runner;
    private readonly IOperationDialogs dialogs;
    private Session? _session;

    public QuickActionsViewModel(IDirectoryWriter writer, OperationRunner runner, IOperationDialogs dialogs, AccessViewModel? access = null)
    {
        this.writer = writer;
        this.runner = runner;
        this.dialogs = dialogs;
        Access = access ?? AccessViewModel.FullAccess();
        Access.Changed += (_, _) => OnAccessChanged();
    }

    public AccessViewModel Access { get; }

    public bool ShowResetPassword => Access.Can(AppPermission.ResetPassword);

    public bool ShowUnlock => CanUnlock && Access.Can(AppPermission.UnlockAccount);

    public bool ShowToggleEnabled => Access.Can(AppPermission.EnableDisableAccount);

    public bool ShowRevokeSessions => Access.Can(AppPermission.RevokeSessions);

    public bool ShowGroupMembership => Access.Can(AppPermission.ManageGroupMembership);

    /// <summary>False for a role that may not change anything, so the action bar is hidden.</summary>
    public bool HasAnyAction => ShowResetPassword || Access.Can(AppPermission.UnlockAccount) || ShowToggleEnabled || ShowRevokeSessions || ShowGroupMembership;

    public bool ShowActionBar => HasUser && HasAnyAction;

    private void OnAccessChanged()
    {
        foreach (var name in new[] { nameof(ShowResetPassword), nameof(ShowUnlock), nameof(ShowToggleEnabled), nameof(ShowRevokeSessions), nameof(ShowGroupMembership), nameof(HasAnyAction), nameof(ShowActionBar) })
        {
            OnPropertyChanged(name);
        }

        foreach (var command in new IRelayCommand[] { ResetPasswordCommand, UnlockCommand, ToggleEnabledCommand, RevokeSessionsCommand, AddToGroupCommand, RemoveFromGroupCommand })
        {
            command.NotifyCanExecuteChanged();
        }
    }

    /// <summary>Called after an action changed something, so the window can reload the user and the search index.</summary>
    public Func<string, Task>? Changed { get; set; }

    /// <summary>Groups the selected user can be added to.</summary>
    public ObservableCollection<GroupSummary> GroupsToAdd { get; } = [];

    private IReadOnlyList<GroupSummary> _allGroups = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasUser), nameof(ToggleEnabledLabel), nameof(CanUnlock), nameof(ShowUnlock), nameof(ShowActionBar))]
    [NotifyCanExecuteChangedFor(nameof(ResetPasswordCommand), nameof(UnlockCommand), nameof(ToggleEnabledCommand), nameof(RevokeSessionsCommand), nameof(AddToGroupCommand), nameof(RemoveFromGroupCommand))]
    public partial UserDetails? User { get; private set; }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(AddToGroupCommand))]
    public partial GroupSummary? SelectedGroupToAdd { get; set; }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ResetPasswordCommand), nameof(UnlockCommand), nameof(ToggleEnabledCommand), nameof(RevokeSessionsCommand), nameof(AddToGroupCommand), nameof(RemoveFromGroupCommand))]
    public partial bool IsRunning { get; private set; }

    [ObservableProperty]
    public partial bool MustChangePassword { get; set; } = true;

    public bool HasUser => User is not null;

    public string ToggleEnabledLabel => User?.Summary.Enabled == false ? "Enable account" : "Disable account";

    public bool CanUnlock => User is { LockedOut: true };

    public void SetGroups(IEnumerable<GroupSummary> groups)
    {
        _allGroups = groups.OrderBy(g => g.DisplayName, StringComparer.CurrentCultureIgnoreCase).ToList();
        RefreshGroupsToAdd();
    }

    public void Attach(Session? session, UserDetails? user)
    {
        _session = session;
        User = user;
        RefreshGroupsToAdd();
    }

    private void RefreshGroupsToAdd()
    {
        GroupsToAdd.Clear();
        SelectedGroupToAdd = null;
        if (User is null)
        {
            return;
        }

        var memberOf = User.Groups.Select(g => g.Id).ToHashSet();
        foreach (var g in _allGroups.Where(g => !memberOf.Contains(g.Id)))
        {
            GroupsToAdd.Add(g);
        }
    }

    private bool CanRun() => User is not null && _session is not null && !IsRunning;

    private bool CanResetPassword() => CanRun() && Access.Can(AppPermission.ResetPassword);

    private bool CanUnlockAccount() => CanRun() && Access.Can(AppPermission.UnlockAccount);

    private bool CanToggleEnabled() => CanRun() && Access.Can(AppPermission.EnableDisableAccount);

    private bool CanRevokeSessions() => CanRun() && Access.Can(AppPermission.RevokeSessions);

    private bool CanChangeGroups() => CanRun() && Access.Can(AppPermission.ManageGroupMembership);

    [RelayCommand(CanExecute = nameof(CanResetPassword))]
    private Task ResetPasswordAsync() => RunAsync(new ResetPasswordAction(writer, User!, MustChangePassword), AppPermission.ResetPassword);

    [RelayCommand(CanExecute = nameof(CanUnlockAccount))]
    private Task UnlockAsync() => RunAsync(new UnlockAccountAction(writer, User!), AppPermission.UnlockAccount);

    [RelayCommand(CanExecute = nameof(CanToggleEnabled))]
    private Task ToggleEnabledAsync() => RunAsync(new SetAccountEnabledAction(writer, User!, !User!.Summary.Enabled), AppPermission.EnableDisableAccount);

    [RelayCommand(CanExecute = nameof(CanRevokeSessions))]
    private Task RevokeSessionsAsync() => RunAsync(new RevokeSessionsAction(writer, User!), AppPermission.RevokeSessions);

    private bool CanAddToGroup() => CanChangeGroups() && SelectedGroupToAdd is not null;

    [RelayCommand(CanExecute = nameof(CanAddToGroup))]
    private Task AddToGroupAsync() => RunAsync(new AddToGroupAction(writer, User!, SelectedGroupToAdd!), AppPermission.ManageGroupMembership);

    [RelayCommand(CanExecute = nameof(CanChangeGroups))]
    private Task RemoveFromGroupAsync(GroupSummary? group) =>
        group is null ? Task.CompletedTask : RunAsync(new RemoveFromGroupAction(writer, User!, group), AppPermission.ManageGroupMembership);

    /// <summary>Preview, confirm, run, report. Exposed for tests through the commands.</summary>
    private async Task RunAsync(UserQuickAction action, AppPermission permission)
    {
        var user = User!;
        IsRunning = true;
        try
        {
            if (!Access.Can(permission))
            {
                await dialogs.ShowResultAsync(action.Name, $"Your role ({Access.RoleName}) cannot do this.", succeeded: false);
                return;
            }

            if (action.BlockedReason is { } reason)
            {
                await dialogs.ShowResultAsync(action.Name, reason, succeeded: false);
                return;
            }

            var changes = await action.PreviewAsync();
            if (changes.Count == 0)
            {
                await dialogs.ShowResultAsync(action.Name, $"Nothing to change for {user.Summary.DisplayName}.", succeeded: true);
                return;
            }

            if (!await dialogs.ConfirmAsync($"{action.Name}: {user.Summary.DisplayName}", changes))
            {
                return;
            }

            var result = await runner.RunAsync(action, _session!);
            if (result.Succeeded)
            {
                var secret = action is ResetPasswordAction reset ? reset.NewPassword : null;
                var message = secret is null
                    ? $"Done. {result.Applied.Count} change{(result.Applied.Count == 1 ? "" : "s")} applied to {user.Summary.DisplayName}."
                    : $"New password for {user.Summary.UserPrincipalName}. It is shown only now.";
                await dialogs.ShowResultAsync(action.Name, message, succeeded: true, secret);
            }
            else
            {
                await dialogs.ShowResultAsync(action.Name, $"Failed: {result.Error}", succeeded: false);
            }

            if (Changed is not null && result.Applied.Count > 0)
            {
                await Changed(user.Summary.Id);
            }
        }
        finally
        {
            IsRunning = false;
        }
    }
}
