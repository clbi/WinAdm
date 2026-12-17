using WinAdm.Core.Model;

namespace WinAdm.Core.Abstractions;

/// <summary>Attributes for a new user. Null means "leave unset".</summary>
public sealed record NewUser(
    string DisplayName,
    string GivenName,
    string Surname,
    string UserPrincipalName,
    string? SamAccountName,
    string? Department,
    string? JobTitle,
    string? Office,
    string? Manager,
    string? MobilePhone,
    string InitialPassword,
    bool MustChangePassword,
    DirectorySource Source,
    string? OrganizationalUnit,
    string? Mail = null,
    string? UsageLocation = null);

/// <summary>Attributes to change on an existing user. Null means "do not touch"; an empty string clears the value.</summary>
public sealed record UserUpdate(
    string? DisplayName = null,
    string? Department = null,
    string? JobTitle = null,
    string? Office = null,
    string? Manager = null,
    string? MobilePhone = null);

/// <summary>Mailbox setup for a new user. Aliases are full SMTP addresses added as proxy addresses.</summary>
public sealed record MailboxSettings(IReadOnlyList<string> Aliases, string? Language, string? TimeZone, bool ArchiveEnabled);

public enum MailboxType
{
    UserMailbox,
    SharedMailbox,
}

/// <summary>Thrown by a writer when the target object does not exist or the change does not apply to it.</summary>
public sealed class DirectoryWriteException(string message) : Exception(message);

/// <summary>
/// Write access to one connected environment. Each method is one primitive change; operations
/// (<see cref="IOperation"/>) combine them and own preview and audit. The live implementation picks
/// the right system per object: AD for synced attributes, Graph for cloud ones, Exchange for mailboxes.
/// Ids are the same ids <see cref="IDirectoryProvider"/> returns.
/// </summary>
public interface IDirectoryWriter
{
    /// <summary>Creates the user and returns its id.</summary>
    Task<string> CreateUserAsync(NewUser user, CancellationToken cancellationToken = default);

    Task UpdateUserAsync(string userId, UserUpdate update, CancellationToken cancellationToken = default);

    Task SetEnabledAsync(string userId, bool enabled, CancellationToken cancellationToken = default);

    Task ResetPasswordAsync(string userId, string newPassword, bool mustChangeAtNextSignIn, CancellationToken cancellationToken = default);

    /// <summary>Clears an AD account lockout. Cloud-only users have no lockout to clear.</summary>
    Task UnlockAsync(string userId, CancellationToken cancellationToken = default);

    /// <summary>Signs the user out everywhere by revoking refresh tokens and session cookies.</summary>
    Task RevokeSessionsAsync(string userId, CancellationToken cancellationToken = default);

    Task AddGroupMemberAsync(string groupId, string userId, CancellationToken cancellationToken = default);

    Task RemoveGroupMemberAsync(string groupId, string userId, CancellationToken cancellationToken = default);

    Task AssignLicenseAsync(string userId, string skuId, CancellationToken cancellationToken = default);

    Task RemoveLicenseAsync(string userId, string skuId, CancellationToken cancellationToken = default);

    /// <summary>Adds aliases and sets regional settings and the online archive.</summary>
    Task ConfigureMailboxAsync(string userId, MailboxSettings settings, CancellationToken cancellationToken = default);

    Task SetMailboxTypeAsync(string userId, MailboxType type, CancellationToken cancellationToken = default);

    /// <summary>Turns automatic replies on with <paramref name="message"/>, or off when it is null.</summary>
    Task SetAutoReplyAsync(string userId, string? message, CancellationToken cancellationToken = default);

    /// <summary>Forwards mail to <paramref name="address"/>, or stops forwarding when it is null.</summary>
    Task SetForwardingAsync(string userId, string? address, bool keepCopy, CancellationToken cancellationToken = default);

    /// <summary>Gives <paramref name="delegateUpn"/> full access to the user's mailbox.</summary>
    Task GrantMailboxFullAccessAsync(string userId, string delegateUpn, CancellationToken cancellationToken = default);

    /// <summary>Moves an AD user to another OU. Cloud-only users have no OU.</summary>
    Task MoveToOrganizationalUnitAsync(string userId, string organizationalUnitDn, CancellationToken cancellationToken = default);
}
