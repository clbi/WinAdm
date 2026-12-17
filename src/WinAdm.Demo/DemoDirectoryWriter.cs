using WinAdm.Core.Abstractions;
using WinAdm.Core.Model;

namespace WinAdm.Demo;

/// <summary>
/// Applies writes to <see cref="DemoData"/> in memory, with the same rules the live backend enforces,
/// so operations can be built and tested without a tenant.
/// </summary>
public sealed class DemoDirectoryWriter(DemoData data, TimeProvider clock) : IDirectoryWriter
{
    private readonly Dictionary<string, DateTimeOffset> _sessionsRevoked = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _mustChangePassword = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, HashSet<string>> _fullAccess = new(StringComparer.OrdinalIgnoreCase);
    private int _created;

    public const int MinimumPasswordLength = 8;

    /// <summary>When sessions were last revoked for a user. Demo-only, for tests and the UI.</summary>
    public DateTimeOffset? SessionsRevokedAt(string userId)
    {
        lock (_sessionsRevoked)
        {
            return _sessionsRevoked.TryGetValue(userId, out var at) ? at : null;
        }
    }

    /// <summary>Whether the user must change password at next sign-in. Demo-only.</summary>
    public bool MustChangePassword(string userId)
    {
        lock (_mustChangePassword)
        {
            return _mustChangePassword.Contains(userId);
        }
    }

    /// <summary>Who has full access to a user's mailbox. Demo-only.</summary>
    public IReadOnlyList<string> MailboxDelegates(string userId)
    {
        lock (_fullAccess)
        {
            return _fullAccess.TryGetValue(userId, out var d) ? [.. d] : [];
        }
    }

    public Task<string> CreateUserAsync(NewUser user, CancellationToken cancellationToken = default)
    {
        ValidatePassword(user.InitialPassword);
        if ((user.Source & DirectorySource.EntraId) == 0)
        {
            throw new DirectoryWriteException("The demo tenant only creates cloud or hybrid users.");
        }

        string id = string.Empty;
        data.Mutate(v =>
        {
            if (v.Details.Values.Any(d => string.Equals(d.Summary.UserPrincipalName, user.UserPrincipalName, StringComparison.OrdinalIgnoreCase)))
            {
                throw new DirectoryWriteException($"{user.UserPrincipalName} already exists.");
            }

            var hybrid = (user.Source & DirectorySource.ActiveDirectory) != 0;
            if (hybrid && string.IsNullOrWhiteSpace(user.SamAccountName))
            {
                throw new DirectoryWriteException("Hybrid users need a SAM account name.");
            }

            id = $"usr-new-{Interlocked.Increment(ref _created):D4}";
            var summary = new UserSummary(id, user.DisplayName, user.Source, user.UserPrincipalName,
                hybrid ? user.SamAccountName : null, user.Mail ?? user.UserPrincipalName, user.Department, user.JobTitle, Enabled: true);
            var ou = user.OrganizationalUnit ?? $"OU=Users,OU=Fabrikam,DC=corp,DC=fabrikam,DC=example";
            v.Details[id] = new UserDetails(
                summary,
                hybrid ? $"CN={user.DisplayName},{ou}" : null,
                user.Manager,
                user.Office,
                user.MobilePhone,
                LockedOut: false,
                PasswordLastSet: clock.GetUtcNow(),
                LastSignIn: null,
                hybrid ? SyncStatus.PendingSync : SyncStatus.CloudOnly,
                Groups: [],
                Licenses: [],
                MfaMethods: [],
                Mailbox: new MailboxInfo(user.Mail ?? user.UserPrincipalName, [], nameof(MailboxType.UserMailbox), AutoReplyEnabled: false, ForwardingAddress: null),
                Devices: []);
        });

        if (user.MustChangePassword)
        {
            lock (_mustChangePassword)
            {
                _mustChangePassword.Add(id);
            }
        }

        return Task.FromResult(id);
    }

    public Task UpdateUserAsync(string userId, UserUpdate update, CancellationToken cancellationToken = default) =>
        Change(userId, d => d with
        {
            Summary = d.Summary with
            {
                DisplayName = update.DisplayName is { Length: > 0 } name ? name : d.Summary.DisplayName,
                Department = Apply(update.Department, d.Summary.Department),
                JobTitle = Apply(update.JobTitle, d.Summary.JobTitle),
            },
            Office = Apply(update.Office, d.Office),
            Manager = Apply(update.Manager, d.Manager),
            MobilePhone = Apply(update.MobilePhone, d.MobilePhone),
        });

    public Task SetEnabledAsync(string userId, bool enabled, CancellationToken cancellationToken = default) =>
        Change(userId, d => d with { Summary = d.Summary with { Enabled = enabled } });

    public Task ResetPasswordAsync(string userId, string newPassword, bool mustChangeAtNextSignIn, CancellationToken cancellationToken = default)
    {
        ValidatePassword(newPassword);
        Change(userId, d => d with { PasswordLastSet = clock.GetUtcNow() });
        lock (_mustChangePassword)
        {
            if (mustChangeAtNextSignIn)
            {
                _mustChangePassword.Add(userId);
            }
            else
            {
                _mustChangePassword.Remove(userId);
            }
        }

        return Task.CompletedTask;
    }

    public Task UnlockAsync(string userId, CancellationToken cancellationToken = default) =>
        Change(userId, d => (d.Summary.Source & DirectorySource.ActiveDirectory) == 0
            ? throw new DirectoryWriteException($"{d.Summary.UserPrincipalName} is cloud-only and has no AD lockout.")
            : d with { LockedOut = false });

    public Task RevokeSessionsAsync(string userId, CancellationToken cancellationToken = default)
    {
        Change(userId, d => d);
        lock (_sessionsRevoked)
        {
            _sessionsRevoked[userId] = clock.GetUtcNow();
        }

        return Task.CompletedTask;
    }

    public Task AddGroupMemberAsync(string groupId, string userId, CancellationToken cancellationToken = default)
    {
        data.Mutate(v =>
        {
            var group = GetGroup(v, groupId);
            var user = GetUser(v, userId);
            if (user.Groups.Any(g => g.Id == group.Id))
            {
                return;
            }

            if (group.Source == DirectorySource.ActiveDirectory && (user.Summary.Source & DirectorySource.ActiveDirectory) == 0)
            {
                throw new DirectoryWriteException($"{group.DisplayName} is an AD group and {user.Summary.UserPrincipalName} is cloud-only.");
            }

            var updated = group with { MemberCount = group.MemberCount + 1 };
            v.Groups[group.Id] = updated;
            v.Details[user.Summary.Id] = user with { Groups = [.. user.Groups, updated] };
        });
        return Task.CompletedTask;
    }

    public Task RemoveGroupMemberAsync(string groupId, string userId, CancellationToken cancellationToken = default)
    {
        data.Mutate(v =>
        {
            var group = GetGroup(v, groupId);
            var user = GetUser(v, userId);
            if (user.Groups.All(g => g.Id != group.Id))
            {
                return;
            }

            v.Groups[group.Id] = group with { MemberCount = group.MemberCount is int n ? Math.Max(0, n - 1) : null };
            v.Details[user.Summary.Id] = user with { Groups = user.Groups.Where(g => g.Id != group.Id).ToList() };
        });
        return Task.CompletedTask;
    }

    public Task AssignLicenseAsync(string userId, string skuId, CancellationToken cancellationToken = default)
    {
        var license = DemoData.AvailableLicenses.FirstOrDefault(l => string.Equals(l.SkuId, skuId, StringComparison.OrdinalIgnoreCase))
            ?? throw new DirectoryWriteException($"The tenant has no license with SKU {skuId}.");
        return Change(userId, d => d.Licenses.Any(l => l.SkuId == license.SkuId) ? d : d with { Licenses = [.. d.Licenses, license] });
    }

    public Task RemoveLicenseAsync(string userId, string skuId, CancellationToken cancellationToken = default) =>
        Change(userId, d => d with { Licenses = d.Licenses.Where(l => !string.Equals(l.SkuId, skuId, StringComparison.OrdinalIgnoreCase)).ToList() });

    public Task ConfigureMailboxAsync(string userId, MailboxSettings settings, CancellationToken cancellationToken = default) =>
        Change(userId, d =>
        {
            var mailbox = RequireMailbox(d);
            var aliases = mailbox.Aliases.Concat(settings.Aliases.Select(a => a.StartsWith("smtp:", StringComparison.OrdinalIgnoreCase) ? a : $"smtp:{a}"))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
            return d with { Mailbox = mailbox with { Aliases = aliases } };
        });

    public Task SetMailboxTypeAsync(string userId, MailboxType type, CancellationToken cancellationToken = default) =>
        Change(userId, d => d with { Mailbox = RequireMailbox(d) with { Type = type.ToString() } });

    public Task SetAutoReplyAsync(string userId, string? message, CancellationToken cancellationToken = default) =>
        Change(userId, d => d with { Mailbox = RequireMailbox(d) with { AutoReplyEnabled = message is not null } });

    public Task SetForwardingAsync(string userId, string? address, bool keepCopy, CancellationToken cancellationToken = default) =>
        Change(userId, d => d with { Mailbox = RequireMailbox(d) with { ForwardingAddress = address } });

    public Task GrantMailboxFullAccessAsync(string userId, string delegateUpn, CancellationToken cancellationToken = default)
    {
        data.Mutate(v =>
        {
            var user = GetUser(v, userId);
            RequireMailbox(user);
            if (!v.Details.Values.Any(d => string.Equals(d.Summary.UserPrincipalName, delegateUpn, StringComparison.OrdinalIgnoreCase)))
            {
                throw new DirectoryWriteException($"{delegateUpn} not found.");
            }
        });
        lock (_fullAccess)
        {
            if (!_fullAccess.TryGetValue(userId, out var delegates))
            {
                _fullAccess[userId] = delegates = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            }

            delegates.Add(delegateUpn);
        }

        return Task.CompletedTask;
    }

    public Task MoveToOrganizationalUnitAsync(string userId, string organizationalUnitDn, CancellationToken cancellationToken = default) =>
        Change(userId, d =>
        {
            if (d.DistinguishedName is null)
            {
                throw new DirectoryWriteException($"{d.Summary.UserPrincipalName} is cloud-only and has no OU.");
            }

            var cn = d.DistinguishedName.Split(',', 2)[0];
            return d with { DistinguishedName = $"{cn},{organizationalUnitDn}" };
        });

    private Task Change(string userId, Func<UserDetails, UserDetails> change)
    {
        data.Mutate(v => v.Details[userId] = change(GetUser(v, userId)));
        return Task.CompletedTask;
    }

    private static UserDetails GetUser(DemoData.MutableView v, string userId) =>
        v.Details.GetValueOrDefault(userId) ?? throw new DirectoryWriteException($"User {userId} not found.");

    private static GroupSummary GetGroup(DemoData.MutableView v, string groupId) =>
        v.Groups.GetValueOrDefault(groupId) ?? throw new DirectoryWriteException($"Group {groupId} not found.");

    private static MailboxInfo RequireMailbox(UserDetails d) =>
        d.Mailbox ?? throw new DirectoryWriteException($"{d.Summary.UserPrincipalName} has no mailbox.");

    private static string? Apply(string? update, string? current) => update switch
    {
        null => current,
        "" => null,
        _ => update,
    };

    private static void ValidatePassword(string password)
    {
        if (password.Length < MinimumPasswordLength)
        {
            throw new DirectoryWriteException($"Passwords must be at least {MinimumPasswordLength} characters.");
        }
    }
}
