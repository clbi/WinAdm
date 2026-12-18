namespace WinAdm.Core.Abstractions;

/// <summary>
/// Points at one object in on-premises AD. Entra Connect reports both values on synced objects
/// (<c>onPremisesSecurityIdentifier</c>, <c>onPremisesDistinguishedName</c>). The SID is the stable key;
/// the DN is a hint that goes stale when the object moves and has not synced since.
/// </summary>
public sealed record OnPremisesObject(string SecurityIdentifier, string? DistinguishedName = null);

/// <summary>
/// Writes to on-premises Active Directory as the logged-on Windows user. The live <see cref="IDirectoryWriter"/>
/// sends every change to an object whose source of authority is AD here, and the rest to Microsoft Graph.
/// Failures are reported as <see cref="DirectoryWriteException"/> with a message an admin can act on.
/// </summary>
public interface IOnPremisesDirectory
{
    /// <summary>Creates an enabled user in <see cref="NewUser.OrganizationalUnit"/> and returns it.</summary>
    Task<OnPremisesObject> CreateUserAsync(NewUser user, OnPremisesObject? manager, CancellationToken cancellationToken = default);

    /// <summary>
    /// Changes attributes. <see cref="UserUpdate.Manager"/> is only read as null (leave), empty (clear) or anything else
    /// (set to <paramref name="manager"/>), since it holds a Graph id that AD does not know.
    /// </summary>
    Task UpdateUserAsync(OnPremisesObject user, UserUpdate update, OnPremisesObject? manager, CancellationToken cancellationToken = default);

    Task SetEnabledAsync(OnPremisesObject user, bool enabled, CancellationToken cancellationToken = default);

    Task ResetPasswordAsync(OnPremisesObject user, string newPassword, bool mustChangeAtNextSignIn, CancellationToken cancellationToken = default);

    Task UnlockAsync(OnPremisesObject user, CancellationToken cancellationToken = default);

    /// <summary>Whether the account is locked out right now, or null if it cannot be read.</summary>
    Task<bool?> IsLockedOutAsync(OnPremisesObject user, CancellationToken cancellationToken = default);

    Task AddGroupMemberAsync(OnPremisesObject group, OnPremisesObject member, CancellationToken cancellationToken = default);

    Task RemoveGroupMemberAsync(OnPremisesObject group, OnPremisesObject member, CancellationToken cancellationToken = default);

    /// <summary>Adds secondary SMTP addresses to <c>proxyAddresses</c>. Entra Connect syncs them to Exchange Online.</summary>
    Task AddProxyAddressesAsync(OnPremisesObject user, IReadOnlyList<string> smtpAddresses, CancellationToken cancellationToken = default);

    Task MoveAsync(OnPremisesObject user, string organizationalUnitDn, CancellationToken cancellationToken = default);
}
