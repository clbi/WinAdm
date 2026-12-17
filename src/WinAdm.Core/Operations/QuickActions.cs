using WinAdm.Core.Abstractions;
using WinAdm.Core.Model;

namespace WinAdm.Core.Operations;

/// <summary>
/// Base for one-click actions on a single user. Preview is computed from the user's current state,
/// so an action that would change nothing previews as empty and executes as a no-op.
/// </summary>
public abstract class UserQuickAction(IDirectoryWriter writer, UserDetails user) : IOperation
{
    protected IDirectoryWriter Writer { get; } = writer;

    protected UserDetails User { get; } = user;

    protected string Target => User.Summary.UserPrincipalName;

    protected string UserId => User.Summary.Id;

    public abstract string Name { get; }

    /// <summary>Why the action cannot run for this user, or null if it can.</summary>
    public virtual string? BlockedReason => null;

    protected abstract IReadOnlyList<PlannedChange> Plan();

    protected abstract Task ApplyAsync(CancellationToken cancellationToken);

    public Task<IReadOnlyList<PlannedChange>> PreviewAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult(BlockedReason is null ? Plan() : []);

    public async Task<OperationResult> ExecuteAsync(CancellationToken cancellationToken = default)
    {
        if (BlockedReason is { } reason)
        {
            return OperationResult.Failure(reason);
        }

        var plan = Plan();
        if (plan.Count == 0)
        {
            return OperationResult.Success([]);
        }

        try
        {
            await ApplyAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (DirectoryWriteException ex)
        {
            return OperationResult.Failure(ex.Message);
        }

        return OperationResult.Success(plan);
    }

    protected static bool HasAd(DirectorySource source) => (source & DirectorySource.ActiveDirectory) != 0;
}

/// <summary>Sets a new random password. The password is never part of the preview or the audit log.</summary>
public sealed class ResetPasswordAction(IDirectoryWriter writer, UserDetails user, bool mustChangeAtNextSignIn = true, string? password = null)
    : UserQuickAction(writer, user)
{
    /// <summary>The new password, to show the admin once after a successful run.</summary>
    public string NewPassword { get; } = password ?? PasswordGenerator.Generate();

    public bool MustChangeAtNextSignIn { get; } = mustChangeAtNextSignIn;

    public override string Name => "Reset password";

    protected override IReadOnlyList<PlannedChange> Plan() =>
    [
        new(Target, "Password", null, "New random password"),
        new(Target, "Must change password at next sign-in", null, MustChangeAtNextSignIn ? "Yes" : "No"),
    ];

    protected override Task ApplyAsync(CancellationToken cancellationToken) =>
        Writer.ResetPasswordAsync(UserId, NewPassword, MustChangeAtNextSignIn, cancellationToken);
}

/// <summary>Clears an AD lockout.</summary>
public sealed class UnlockAccountAction(IDirectoryWriter writer, UserDetails user) : UserQuickAction(writer, user)
{
    public override string Name => "Unlock account";

    public override string? BlockedReason => HasAd(User.Summary.Source) ? null : "Cloud-only users have no AD lockout to clear.";

    protected override IReadOnlyList<PlannedChange> Plan() =>
        User.LockedOut ? [new(Target, "Locked out", "Yes", "No")] : [];

    protected override Task ApplyAsync(CancellationToken cancellationToken) => Writer.UnlockAsync(UserId, cancellationToken);
}

/// <summary>Enables or disables sign-in.</summary>
public sealed class SetAccountEnabledAction(IDirectoryWriter writer, UserDetails user, bool enabled) : UserQuickAction(writer, user)
{
    public bool Enabled { get; } = enabled;

    public override string Name => Enabled ? "Enable account" : "Disable account";

    protected override IReadOnlyList<PlannedChange> Plan() =>
        User.Summary.Enabled == Enabled ? [] : [new(Target, "Account enabled", Yes(User.Summary.Enabled), Yes(Enabled))];

    protected override Task ApplyAsync(CancellationToken cancellationToken) => Writer.SetEnabledAsync(UserId, Enabled, cancellationToken);

    private static string Yes(bool value) => value ? "Yes" : "No";
}

/// <summary>Signs the user out of all apps and devices.</summary>
public sealed class RevokeSessionsAction(IDirectoryWriter writer, UserDetails user) : UserQuickAction(writer, user)
{
    public override string Name => "Sign out everywhere";

    protected override IReadOnlyList<PlannedChange> Plan() => [new(Target, "Sign-in sessions", "Active", "Revoked")];

    protected override Task ApplyAsync(CancellationToken cancellationToken) => Writer.RevokeSessionsAsync(UserId, cancellationToken);
}

/// <summary>Adds the user to a group.</summary>
public sealed class AddToGroupAction(IDirectoryWriter writer, UserDetails user, GroupSummary group) : UserQuickAction(writer, user)
{
    public GroupSummary Group { get; } = group;

    public override string Name => $"Add to {Group.DisplayName}";

    public override string? BlockedReason =>
        Group.Source == DirectorySource.ActiveDirectory && !HasAd(User.Summary.Source)
            ? $"{Group.DisplayName} is an on-prem AD group and {User.Summary.DisplayName} is cloud-only."
            : null;

    protected override IReadOnlyList<PlannedChange> Plan() =>
        User.Groups.Any(g => g.Id == Group.Id) ? [] : [new(Target, "Group membership", null, Group.DisplayName)];

    protected override Task ApplyAsync(CancellationToken cancellationToken) => Writer.AddGroupMemberAsync(Group.Id, UserId, cancellationToken);
}

/// <summary>Removes the user from a group.</summary>
public sealed class RemoveFromGroupAction(IDirectoryWriter writer, UserDetails user, GroupSummary group) : UserQuickAction(writer, user)
{
    public GroupSummary Group { get; } = group;

    public override string Name => $"Remove from {Group.DisplayName}";

    protected override IReadOnlyList<PlannedChange> Plan() =>
        User.Groups.Any(g => g.Id == Group.Id) ? [new(Target, "Group membership", Group.DisplayName, null)] : [];

    protected override Task ApplyAsync(CancellationToken cancellationToken) => Writer.RemoveGroupMemberAsync(Group.Id, UserId, cancellationToken);
}
