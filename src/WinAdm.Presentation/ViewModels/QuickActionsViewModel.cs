using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using WinAdm.Core.Abstractions;
using WinAdm.Core.Model;
using WinAdm.Core.Operations;
using WinAdm.Presentation.Dialogs;

namespace WinAdm.Presentation.ViewModels;

/// <summary>
/// One-click actions for the selected user. Every action shows a preview first,
/// runs through <see cref="OperationRunner"/> (so it is audited) and then reloads the user.
/// </summary>
public sealed partial class QuickActionsViewModel(IDirectoryWriter writer, OperationRunner runner, IOperationDialogs dialogs) : ObservableObject
{
    private Session? _session;

    /// <summary>Called after an action changed something, so the window can reload the user and the search index.</summary>
    public Func<string, Task>? Changed { get; set; }

    /// <summary>Groups the selected user can be added to.</summary>
    public ObservableCollection<GroupSummary> GroupsToAdd { get; } = [];

    private IReadOnlyList<GroupSummary> _allGroups = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasUser), nameof(ToggleEnabledLabel), nameof(CanUnlock))]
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

    [RelayCommand(CanExecute = nameof(CanRun))]
    private Task ResetPasswordAsync() => RunAsync(new ResetPasswordAction(writer, User!, MustChangePassword));

    [RelayCommand(CanExecute = nameof(CanRun))]
    private Task UnlockAsync() => RunAsync(new UnlockAccountAction(writer, User!));

    [RelayCommand(CanExecute = nameof(CanRun))]
    private Task ToggleEnabledAsync() => RunAsync(new SetAccountEnabledAction(writer, User!, !User!.Summary.Enabled));

    [RelayCommand(CanExecute = nameof(CanRun))]
    private Task RevokeSessionsAsync() => RunAsync(new RevokeSessionsAction(writer, User!));

    private bool CanAddToGroup() => CanRun() && SelectedGroupToAdd is not null;

    [RelayCommand(CanExecute = nameof(CanAddToGroup))]
    private Task AddToGroupAsync() => RunAsync(new AddToGroupAction(writer, User!, SelectedGroupToAdd!));

    [RelayCommand(CanExecute = nameof(CanRun))]
    private Task RemoveFromGroupAsync(GroupSummary? group) =>
        group is null ? Task.CompletedTask : RunAsync(new RemoveFromGroupAction(writer, User!, group));

    /// <summary>Preview, confirm, run, report. Exposed for tests through the commands.</summary>
    private async Task RunAsync(UserQuickAction action)
    {
        var user = User!;
        IsRunning = true;
        try
        {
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
