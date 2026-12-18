using System.Globalization;
using System.Text;
using WinAdm.Core.Abstractions;

namespace WinAdm.ActiveDirectory;

/// <summary>
/// Writes users and groups in on-premises AD over LDAP. Objects are found by SID, so a user that was moved
/// since the last Entra Connect sync is still found. The session is opened on first use and reused; a broken
/// connection is dropped and reopened on the next call.
/// </summary>
/// <remarks>The rights each method needs on the OU are listed in docs/permissions.md.</remarks>
public sealed class ActiveDirectoryWriter(Func<ILdapSession> connect, TimeProvider? clock = null) : IOnPremisesDirectory, IDisposable
{
    /// <summary>After a failed connect, calls fail straight away for this long instead of waiting on the network again.</summary>
    internal static readonly TimeSpan RetryConnectAfter = TimeSpan.FromMinutes(1);

    // userAccountControl flags (MS-ADTS 2.2.16).
    internal const int AccountDisable = 0x2;
    internal const int NormalAccount = 0x200;

    // msDS-User-Account-Control-Computed: UF_LOCKOUT.
    private const int LockoutFlag = 0x10;

    private readonly Lock _lock = new();
    private readonly TimeProvider _clock = clock ?? TimeProvider.System;
    private ILdapSession? _session;
    private (DateTimeOffset At, string Message)? _connectFailure;

    public void Dispose()
    {
        lock (_lock)
        {
            _session?.Dispose();
            _session = null;
        }
    }

    public Task<OnPremisesObject> CreateUserAsync(NewUser user, OnPremisesObject? manager, CancellationToken cancellationToken = default) =>
        Run("create the user", cancellationToken, s =>
        {
            if (string.IsNullOrWhiteSpace(user.OrganizationalUnit))
            {
                throw new DirectoryWriteException("AD users need an OU. Set one in the template.");
            }

            if (string.IsNullOrWhiteSpace(user.SamAccountName))
            {
                throw new DirectoryWriteException("AD users need a SAM account name.");
            }

            RequireEncryption(s, "set the initial password");
            var managerDn = manager is null ? null : Find(s, manager, "manager").DistinguishedName;
            var dn = $"CN={LdapText.EscapeRdnValue(user.DisplayName)},{user.OrganizationalUnit.Trim()}";

            var attributes = new List<LdapModification>
            {
                LdapModification.Replace("objectClass", "user"),
                LdapModification.Replace("sAMAccountName", user.SamAccountName),
                LdapModification.Replace("userPrincipalName", user.UserPrincipalName),
                LdapModification.Replace("displayName", user.DisplayName),
                LdapModification.Replace("givenName", user.GivenName),
                LdapModification.Replace("sn", user.Surname),

                // Created disabled; enabled once the password is set, so it never exists enabled without one.
                LdapModification.Replace("userAccountControl", Int(NormalAccount | AccountDisable)),
            };
            AddIfSet(attributes, "department", user.Department);
            AddIfSet(attributes, "title", user.JobTitle);
            AddIfSet(attributes, "physicalDeliveryOfficeName", user.Office);
            AddIfSet(attributes, "mobile", user.MobilePhone);
            AddIfSet(attributes, "manager", managerDn);
            if (!string.IsNullOrWhiteSpace(user.Mail))
            {
                attributes.Add(LdapModification.Replace("mail", user.Mail));
                attributes.Add(LdapModification.Replace("proxyAddresses", "SMTP:" + user.Mail));
            }

            try
            {
                s.Add(dn, attributes);
            }
            catch (LdapOperationException e) when (e.Code == LdapResultCode.EntryAlreadyExists)
            {
                throw new DirectoryWriteException($"An object named {user.DisplayName} already exists in {user.OrganizationalUnit}.");
            }
            catch (LdapOperationException e) when (e.Code == LdapResultCode.NoSuchObject)
            {
                throw new DirectoryWriteException($"The OU {user.OrganizationalUnit} does not exist.");
            }

            try
            {
                s.Modify(dn, [LdapModification.Replace("unicodePwd", PasswordValue(user.InitialPassword))]);
                s.Modify(dn,
                [
                    LdapModification.Replace("userAccountControl", Int(NormalAccount)),
                    LdapModification.Replace("pwdLastSet", user.MustChangePassword ? "0" : "-1"),
                ]);
            }
            catch (LdapOperationException e)
            {
                // Do not leave a half-made account behind. The error that matters is the original one.
                try
                {
                    s.Delete(dn);
                }
                catch (LdapOperationException)
                {
                }

                throw Translate(e, "set the initial password");
            }

            var created = s.Get(dn, "objectSid")
                ?? throw new DirectoryWriteException($"{user.UserPrincipalName} was created but cannot be read back.");
            var sid = created.GetBytes("objectSid") is { } bytes
                ? LdapText.SidToString(bytes)
                : throw new DirectoryWriteException($"{user.UserPrincipalName} was created but has no SID.");
            return new OnPremisesObject(sid, created.DistinguishedName);
        });

    public Task UpdateUserAsync(OnPremisesObject user, UserUpdate update, OnPremisesObject? manager, CancellationToken cancellationToken = default) =>
        Run("update the user", cancellationToken, s =>
        {
            var entry = Find(s, user, "user");
            var changes = new List<LdapModification>();
            if (update.DisplayName is { Length: > 0 } name)
            {
                changes.Add(LdapModification.Replace("displayName", name));
            }

            Set(changes, "department", update.Department);
            Set(changes, "title", update.JobTitle);
            Set(changes, "physicalDeliveryOfficeName", update.Office);
            Set(changes, "mobile", update.MobilePhone);
            if (update.Manager is "")
            {
                changes.Add(LdapModification.Replace("manager"));
            }
            else if (update.Manager is not null)
            {
                var managerDn = manager is null
                    ? throw new DirectoryWriteException("The manager has no AD account. A synced user's manager must be an AD user.")
                    : Find(s, manager, "manager").DistinguishedName;
                changes.Add(LdapModification.Replace("manager", managerDn));
            }

            if (changes.Count > 0)
            {
                s.Modify(entry.DistinguishedName, changes);
            }

            return true;
        });

    public Task SetEnabledAsync(OnPremisesObject user, bool enabled, CancellationToken cancellationToken = default) =>
        Run(enabled ? "enable the account" : "disable the account", cancellationToken, s =>
        {
            var entry = Find(s, user, "user", "userAccountControl");
            var current = int.TryParse(entry.GetString("userAccountControl"), NumberStyles.Integer, CultureInfo.InvariantCulture, out var uac) ? uac : NormalAccount;
            var next = enabled ? current & ~AccountDisable : current | AccountDisable;
            if (next != current)
            {
                s.Modify(entry.DistinguishedName, [LdapModification.Replace("userAccountControl", Int(next))]);
            }

            return true;
        });

    public Task ResetPasswordAsync(OnPremisesObject user, string newPassword, bool mustChangeAtNextSignIn, CancellationToken cancellationToken = default) =>
        Run("reset the password", cancellationToken, s =>
        {
            RequireEncryption(s, "reset passwords");
            var entry = Find(s, user, "user");
            s.Modify(entry.DistinguishedName, [LdapModification.Replace("unicodePwd", PasswordValue(newPassword))]);
            s.Modify(entry.DistinguishedName, [LdapModification.Replace("pwdLastSet", mustChangeAtNextSignIn ? "0" : "-1")]);
            return true;
        });

    public Task UnlockAsync(OnPremisesObject user, CancellationToken cancellationToken = default) =>
        Run("unlock the account", cancellationToken, s =>
        {
            var entry = Find(s, user, "user");
            s.Modify(entry.DistinguishedName, [LdapModification.Replace("lockoutTime", "0")]);
            return true;
        });

    public async Task<bool?> IsLockedOutAsync(OnPremisesObject user, CancellationToken cancellationToken = default)
    {
        try
        {
            return await Run("read the lockout state", cancellationToken, s =>
            {
                // A constructed attribute: AD computes it against the lockout duration, and only returns it on a base search.
                var entry = s.Get(LdapText.SidDn(user.SecurityIdentifier), "msDS-User-Account-Control-Computed");
                return entry?.GetString("msDS-User-Account-Control-Computed") is { } value
                    && int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var flags)
                    ? (bool?)((flags & LockoutFlag) != 0)
                    : null;
            }).ConfigureAwait(false);
        }
        catch (DirectoryWriteException)
        {
            return null;
        }
    }

    public Task AddGroupMemberAsync(OnPremisesObject group, OnPremisesObject member, CancellationToken cancellationToken = default) =>
        Run("add the group member", cancellationToken, s =>
        {
            var g = Find(s, group, "group");
            var m = Find(s, member, "user");
            try
            {
                s.Modify(g.DistinguishedName, [LdapModification.Add("member", m.DistinguishedName)]);
            }
            catch (LdapOperationException e) when (e.Code is LdapResultCode.AttributeOrValueExists or LdapResultCode.EntryAlreadyExists)
            {
                // Already a member.
            }

            return true;
        });

    public Task RemoveGroupMemberAsync(OnPremisesObject group, OnPremisesObject member, CancellationToken cancellationToken = default) =>
        Run("remove the group member", cancellationToken, s =>
        {
            var g = Find(s, group, "group");
            var m = Find(s, member, "user");
            try
            {
                s.Modify(g.DistinguishedName, [LdapModification.Delete("member", m.DistinguishedName)]);
            }
            catch (LdapOperationException e) when (e.Code is LdapResultCode.NoSuchAttribute)
            {
                // Not a member.
            }
            catch (LdapOperationException e) when (e.Code is LdapResultCode.UnwillingToPerform)
            {
                throw new DirectoryWriteException(
                    $"AD will not remove {LdapText.FirstRdn(m.DistinguishedName)} from {LdapText.FirstRdn(g.DistinguishedName)}. " +
                    "It is probably the user's primary group (usually Domain Users), which cannot be removed this way.");
            }

            return true;
        });

    public Task AddProxyAddressesAsync(OnPremisesObject user, IReadOnlyList<string> smtpAddresses, CancellationToken cancellationToken = default) =>
        Run("add mail aliases", cancellationToken, s =>
        {
            var entry = Find(s, user, "user", "proxyAddresses");
            var existing = entry.GetStrings("proxyAddresses");
            var toAdd = smtpAddresses
                .Select(a => a.StartsWith("smtp:", StringComparison.OrdinalIgnoreCase) ? a[5..] : a)
                .Where(a => !existing.Any(e => e.Length > 5 && string.Equals(e[5..], a, StringComparison.OrdinalIgnoreCase)))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .Select(a => (object)("smtp:" + a))
                .ToArray();
            if (toAdd.Length > 0)
            {
                s.Modify(entry.DistinguishedName, [LdapModification.Add("proxyAddresses", toAdd)]);
            }

            return true;
        });

    public Task MoveAsync(OnPremisesObject user, string organizationalUnitDn, CancellationToken cancellationToken = default) =>
        Run("move the user", cancellationToken, s =>
        {
            var entry = Find(s, user, "user");
            var target = organizationalUnitDn.Trim();
            if (string.Equals(LdapText.Parent(entry.DistinguishedName), target, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            if (s.Get(target) is null)
            {
                throw new DirectoryWriteException($"The OU {target} does not exist.");
            }

            try
            {
                s.Move(entry.DistinguishedName, target);
            }
            catch (LdapOperationException e) when (e.Code == LdapResultCode.EntryAlreadyExists)
            {
                throw new DirectoryWriteException($"{target} already holds an object named {LdapText.FirstRdn(entry.DistinguishedName)}.");
            }

            return true;
        });

    /// <summary>AD takes a new password as the quoted string in UTF-16LE.</summary>
    internal static byte[] PasswordValue(string password) => Encoding.Unicode.GetBytes($"\"{password}\"");

    private static string Int(int value) => value.ToString(CultureInfo.InvariantCulture);

    private static void AddIfSet(List<LdapModification> attributes, string name, string? value)
    {
        if (!string.IsNullOrWhiteSpace(value))
        {
            attributes.Add(LdapModification.Replace(name, value));
        }
    }

    /// <summary>Null leaves the attribute alone, empty clears it.</summary>
    private static void Set(List<LdapModification> changes, string name, string? value)
    {
        if (value is null)
        {
            return;
        }

        changes.Add(value.Length == 0 ? LdapModification.Replace(name) : LdapModification.Replace(name, value));
    }

    private static void RequireEncryption(ILdapSession s, string what)
    {
        if (!s.IsEncrypted)
        {
            throw new DirectoryWriteException($"AD only lets WinAdm {what} over an encrypted connection. Turn on ActiveDirectory:UseLdaps or allow Kerberos sealing.");
        }
    }

    private static LdapEntry Find(ILdapSession s, OnPremisesObject target, string kind, params string[] attributes)
    {
        var entry = s.Get(LdapText.SidDn(target.SecurityIdentifier), attributes);
        if (entry is null && target.DistinguishedName is { Length: > 0 } dn)
        {
            entry = s.Get(dn, attributes);
        }

        return entry ?? throw new DirectoryWriteException(
            $"The {kind} {target.DistinguishedName ?? target.SecurityIdentifier} was not found in Active Directory.");
    }

    private Task<T> Run<T>(string what, CancellationToken cancellationToken, Func<ILdapSession, T> action) =>
        Task.Run(
            () =>
            {
                lock (_lock)
                {
                    ILdapSession session;
                    if (_session is null && _connectFailure is { } failure && _clock.GetUtcNow() - failure.At < RetryConnectAfter)
                    {
                        throw new DirectoryWriteException(failure.Message);
                    }

                    try
                    {
                        session = _session ??= connect();
                        _connectFailure = null;
                    }
                    catch (LdapUnavailableException e)
                    {
                        _connectFailure = (_clock.GetUtcNow(), e.Message);
                        throw new DirectoryWriteException(e.Message);
                    }

                    try
                    {
                        return action(session);
                    }
                    catch (LdapOperationException e)
                    {
                        throw Translate(e, what);
                    }
                    catch (LdapUnavailableException e)
                    {
                        _session?.Dispose();
                        _session = null;
                        throw new DirectoryWriteException(e.Message);
                    }
                }
            },
            cancellationToken);

    private static DirectoryWriteException Translate(LdapOperationException e, string what) => e.Code switch
    {
        LdapResultCode.InsufficientAccessRights => new DirectoryWriteException(
            $"Access denied in Active Directory when trying to {what}. Your account needs this right delegated on the OU " +
            "(see docs/permissions.md). Accounts protected by AdminSDHolder (adminCount=1) do not inherit OU delegation."),
        LdapResultCode.ConstraintViolation or LdapResultCode.UnwillingToPerform when what.Contains("password", StringComparison.Ordinal) =>
            new DirectoryWriteException($"AD refused the password: it does not meet the domain's password policy ({e.Message})."),
        _ => new DirectoryWriteException($"Active Directory could not {what}: {e.Message}"),
    };
}
