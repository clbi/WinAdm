using System.Net;
using Microsoft.Graph;
using Microsoft.Graph.Models;
using Microsoft.Graph.Models.ODataErrors;
using Microsoft.Graph.Users.Item.AssignLicense;
using WinAdm.Core.Abstractions;
using GraphUser = Microsoft.Graph.Models.User;
using MailboxSettings = WinAdm.Core.Abstractions.MailboxSettings;

namespace WinAdm.Graph;

/// <summary>
/// The live <see cref="IDirectoryWriter"/>. Each change goes to the system that owns the object: synced users and
/// groups (<c>onPremisesSyncEnabled</c>) are written in AD through <see cref="IOnPremisesDirectory"/>, everything
/// else through Microsoft Graph with the technician's delegated token. Sessions and licenses are always Graph.
/// </summary>
/// <remarks>
/// A user created in AD does not exist in Entra ID until Entra Connect has synced it, so <see cref="CreateUserAsync"/>
/// returns <c>ad:&lt;SID&gt;</c> for it. AD changes work on that id straight away; cloud changes (licenses, cloud groups)
/// look the user up by SID and explain that the account has not synced yet if it is not there.
/// Exchange Online has no connector yet, so mailbox changes are refused with an explanation.
/// </remarks>
public sealed class GraphDirectoryWriter(GraphServiceClient graph, IOnPremisesDirectory? activeDirectory) : IDirectoryWriter
{
    /// <summary>Prefix of ids for users created in AD that have not synced to Entra ID yet.</summary>
    public const string OnPremisesIdPrefix = "ad:";

    internal const string ExchangeNotConnected =
        "WinAdm cannot change mailboxes yet: the Exchange Online connector is not built. Make this change in the Exchange admin center.";

    private static readonly string[] UserFields =
        ["id", "displayName", "userPrincipalName", "onPremisesSyncEnabled", "onPremisesSecurityIdentifier", "onPremisesDistinguishedName"];

    private static readonly string[] GroupFields =
        ["id", "displayName", "groupTypes", "onPremisesSyncEnabled", "onPremisesSecurityIdentifier"];

    public async Task<string> CreateUserAsync(NewUser user, CancellationToken cancellationToken = default)
    {
        if ((user.Source & Core.Model.DirectorySource.ActiveDirectory) != 0)
        {
            var ad = RequireActiveDirectory(user.UserPrincipalName);
            var manager = user.Manager is { Length: > 0 } managerId ? await ManagerInAdAsync(managerId, cancellationToken).ConfigureAwait(false) : null;
            var created = await ad.CreateUserAsync(user, manager, cancellationToken).ConfigureAwait(false);
            return OnPremisesIdPrefix + created.SecurityIdentifier;
        }

        var body = new GraphUser
        {
            AccountEnabled = true,
            DisplayName = user.DisplayName,
            GivenName = user.GivenName,
            Surname = user.Surname,
            UserPrincipalName = user.UserPrincipalName,
            MailNickname = MailNickname(user.UserPrincipalName),
            PasswordProfile = new PasswordProfile { Password = user.InitialPassword, ForceChangePasswordNextSignIn = user.MustChangePassword },
            Department = Blank(user.Department),
            JobTitle = Blank(user.JobTitle),
            OfficeLocation = Blank(user.Office),
            MobilePhone = Blank(user.MobilePhone),
            UsageLocation = Blank(user.UsageLocation),
            Mail = Blank(user.Mail),
        };

        var createdUser = await Call("create the user", user.UserPrincipalName,
            () => graph.Users.PostAsync(body, cancellationToken: cancellationToken)).ConfigureAwait(false);
        var id = createdUser?.Id ?? throw new DirectoryWriteException($"Graph did not return an id for {user.UserPrincipalName}.");

        if (user.Manager is { Length: > 0 } manager2)
        {
            await SetManagerAsync(id, manager2, user.UserPrincipalName, cancellationToken).ConfigureAwait(false);
        }

        return id;
    }

    public async Task UpdateUserAsync(string userId, UserUpdate update, CancellationToken cancellationToken = default)
    {
        var target = await ResolveUserAsync(userId, cancellationToken).ConfigureAwait(false);
        if (target.OnPremises is { } onPrem)
        {
            var manager = update.Manager is { Length: > 0 } managerId ? await ManagerInAdAsync(managerId, cancellationToken).ConfigureAwait(false) : null;
            await RequireActiveDirectory(target.Name).UpdateUserAsync(onPrem, update, manager, cancellationToken).ConfigureAwait(false);
            return;
        }

        var body = new GraphUser();
        var changed = false;
        if (update.DisplayName is { Length: > 0 } name)
        {
            body.DisplayName = name;
            changed = true;
        }

        changed |= Apply(update.Department, v => body.Department = v);
        changed |= Apply(update.JobTitle, v => body.JobTitle = v);
        changed |= Apply(update.Office, v => body.OfficeLocation = v);
        changed |= Apply(update.MobilePhone, v => body.MobilePhone = v);
        if (changed)
        {
            await Call("update the user", target.Name, () => graph.Users[target.GraphId].PatchAsync(body, cancellationToken: cancellationToken)).ConfigureAwait(false);
        }

        if (update.Manager is "")
        {
            await Call("remove the manager", target.Name, async () =>
            {
                try
                {
                    await graph.Users[target.GraphId].Manager.Ref.DeleteAsync(cancellationToken: cancellationToken).ConfigureAwait(false);
                }
                catch (ODataError e) when (e.ResponseStatusCode == (int)HttpStatusCode.NotFound)
                {
                    // Had no manager.
                }

                return true;
            }).ConfigureAwait(false);
        }
        else if (update.Manager is { } managerId)
        {
            await SetManagerAsync(target.GraphId!, managerId, target.Name, cancellationToken).ConfigureAwait(false);
        }
    }

    public async Task SetEnabledAsync(string userId, bool enabled, CancellationToken cancellationToken = default)
    {
        var target = await ResolveUserAsync(userId, cancellationToken).ConfigureAwait(false);
        if (target.OnPremises is { } onPrem)
        {
            await RequireActiveDirectory(target.Name).SetEnabledAsync(onPrem, enabled, cancellationToken).ConfigureAwait(false);
            return;
        }

        await Call(enabled ? "enable the account" : "disable the account", target.Name,
            () => graph.Users[target.GraphId].PatchAsync(new GraphUser { AccountEnabled = enabled }, cancellationToken: cancellationToken)).ConfigureAwait(false);
    }

    public async Task ResetPasswordAsync(string userId, string newPassword, bool mustChangeAtNextSignIn, CancellationToken cancellationToken = default)
    {
        var target = await ResolveUserAsync(userId, cancellationToken).ConfigureAwait(false);
        if (target.OnPremises is { } onPrem)
        {
            await RequireActiveDirectory(target.Name).ResetPasswordAsync(onPrem, newPassword, mustChangeAtNextSignIn, cancellationToken).ConfigureAwait(false);
            return;
        }

        var body = new GraphUser
        {
            PasswordProfile = new PasswordProfile { Password = newPassword, ForceChangePasswordNextSignIn = mustChangeAtNextSignIn },
        };
        await Call("reset the password", target.Name, () => graph.Users[target.GraphId].PatchAsync(body, cancellationToken: cancellationToken)).ConfigureAwait(false);
    }

    public async Task UnlockAsync(string userId, CancellationToken cancellationToken = default)
    {
        var target = await ResolveUserAsync(userId, cancellationToken).ConfigureAwait(false);
        if (target.OnPremises is not { } onPrem)
        {
            throw new DirectoryWriteException($"{target.Name} is cloud-only and has no AD lockout. Entra smart lockout clears by itself.");
        }

        await RequireActiveDirectory(target.Name).UnlockAsync(onPrem, cancellationToken).ConfigureAwait(false);
    }

    public async Task RevokeSessionsAsync(string userId, CancellationToken cancellationToken = default)
    {
        var target = await ResolveCloudUserAsync(userId, cancellationToken).ConfigureAwait(false);
        await Call("sign the user out", target.Name,
            () => graph.Users[target.GraphId].RevokeSignInSessions.PostAsRevokeSignInSessionsPostResponseAsync(cancellationToken: cancellationToken)).ConfigureAwait(false);
    }

    public async Task AddGroupMemberAsync(string groupId, string userId, CancellationToken cancellationToken = default)
    {
        var group = await ResolveGroupAsync(groupId, cancellationToken).ConfigureAwait(false);
        if (group.OnPremises is { } adGroup)
        {
            var user = await ResolveUserAsync(userId, cancellationToken).ConfigureAwait(false);
            var member = user.OnPremises
                ?? throw new DirectoryWriteException($"{group.Name} is an on-prem AD group and {user.Name} is cloud-only.");
            await RequireActiveDirectory(group.Name).AddGroupMemberAsync(adGroup, member, cancellationToken).ConfigureAwait(false);
            return;
        }

        var cloudUser = await ResolveCloudUserAsync(userId, cancellationToken).ConfigureAwait(false);
        var reference = new ReferenceCreate { OdataId = $"https://graph.microsoft.com/v1.0/directoryObjects/{cloudUser.GraphId}" };
        await Call($"add {cloudUser.Name} to {group.Name}", group.Name, async () =>
        {
            try
            {
                await graph.Groups[groupId].Members.Ref.PostAsync(reference, cancellationToken: cancellationToken).ConfigureAwait(false);
            }
            catch (ODataError e) when (e.ResponseStatusCode == (int)HttpStatusCode.BadRequest
                && e.Error?.Message?.Contains("already exist", StringComparison.OrdinalIgnoreCase) == true)
            {
                // Already a member.
            }

            return true;
        }).ConfigureAwait(false);
    }

    public async Task RemoveGroupMemberAsync(string groupId, string userId, CancellationToken cancellationToken = default)
    {
        var group = await ResolveGroupAsync(groupId, cancellationToken).ConfigureAwait(false);
        if (group.OnPremises is { } adGroup)
        {
            var user = await ResolveUserAsync(userId, cancellationToken).ConfigureAwait(false);
            var member = user.OnPremises
                ?? throw new DirectoryWriteException($"{group.Name} is an on-prem AD group and {user.Name} is cloud-only, so it cannot be a member.");
            await RequireActiveDirectory(group.Name).RemoveGroupMemberAsync(adGroup, member, cancellationToken).ConfigureAwait(false);
            return;
        }

        var cloudUser = await ResolveCloudUserAsync(userId, cancellationToken).ConfigureAwait(false);
        await Call($"remove {cloudUser.Name} from {group.Name}", group.Name, async () =>
        {
            try
            {
                await graph.Groups[groupId].Members[cloudUser.GraphId].Ref.DeleteAsync(cancellationToken: cancellationToken).ConfigureAwait(false);
            }
            catch (ODataError e) when (e.ResponseStatusCode == (int)HttpStatusCode.NotFound)
            {
                // Not a member.
            }

            return true;
        }).ConfigureAwait(false);
    }

    public Task AssignLicenseAsync(string userId, string skuId, CancellationToken cancellationToken = default) =>
        ChangeLicenseAsync(userId, skuId, assign: true, cancellationToken);

    public Task RemoveLicenseAsync(string userId, string skuId, CancellationToken cancellationToken = default) =>
        ChangeLicenseAsync(userId, skuId, assign: false, cancellationToken);

    public async Task ConfigureMailboxAsync(string userId, MailboxSettings settings, CancellationToken cancellationToken = default)
    {
        var needsExchange = settings.Language is not null || settings.TimeZone is not null || settings.ArchiveEnabled;
        if (settings.Aliases.Count == 0 && !needsExchange)
        {
            return;
        }

        if (settings.Aliases.Count > 0)
        {
            // For synced users the aliases are proxyAddresses in AD, which Entra Connect carries to Exchange Online.
            var target = await ResolveUserAsync(userId, cancellationToken).ConfigureAwait(false);
            if (target.OnPremises is not { } onPrem)
            {
                throw new DirectoryWriteException(ExchangeNotConnected);
            }

            await RequireActiveDirectory(target.Name).AddProxyAddressesAsync(onPrem, settings.Aliases, cancellationToken).ConfigureAwait(false);
        }

        if (needsExchange)
        {
            throw new DirectoryWriteException(
                (settings.Aliases.Count > 0 ? "The aliases were added in AD. " : string.Empty) +
                "Mailbox language, time zone and archive need the Exchange Online connector, which is not built yet. Set them in the Exchange admin center.");
        }
    }

    public Task SetMailboxTypeAsync(string userId, MailboxType type, CancellationToken cancellationToken = default) =>
        throw new DirectoryWriteException(ExchangeNotConnected);

    public Task SetAutoReplyAsync(string userId, string? message, CancellationToken cancellationToken = default) =>
        throw new DirectoryWriteException(ExchangeNotConnected);

    public Task SetForwardingAsync(string userId, string? address, bool keepCopy, CancellationToken cancellationToken = default) =>
        throw new DirectoryWriteException(ExchangeNotConnected);

    public Task GrantMailboxFullAccessAsync(string userId, string delegateUpn, CancellationToken cancellationToken = default) =>
        throw new DirectoryWriteException(ExchangeNotConnected);

    public async Task MoveToOrganizationalUnitAsync(string userId, string organizationalUnitDn, CancellationToken cancellationToken = default)
    {
        var target = await ResolveUserAsync(userId, cancellationToken).ConfigureAwait(false);
        if (target.OnPremises is not { } onPrem)
        {
            throw new DirectoryWriteException($"{target.Name} is cloud-only and has no OU.");
        }

        await RequireActiveDirectory(target.Name).MoveAsync(onPrem, organizationalUnitDn, cancellationToken).ConfigureAwait(false);
    }

    private async Task ChangeLicenseAsync(string userId, string skuId, bool assign, CancellationToken cancellationToken)
    {
        if (!Guid.TryParse(skuId, out var sku))
        {
            throw new DirectoryWriteException($"{skuId} is not a license SKU id.");
        }

        var target = await ResolveCloudUserAsync(userId, cancellationToken).ConfigureAwait(false);
        var body = new AssignLicensePostRequestBody
        {
            AddLicenses = assign ? [new AssignedLicense { SkuId = sku, DisabledPlans = [] }] : [],
            RemoveLicenses = assign ? [] : [sku],
        };
        await Call(assign ? "assign the license" : "remove the license", target.Name,
            () => graph.Users[target.GraphId].AssignLicense.PostAsync(body, cancellationToken: cancellationToken)).ConfigureAwait(false);
    }

    private async Task SetManagerAsync(string userGraphId, string managerId, string name, CancellationToken cancellationToken)
    {
        if (managerId.StartsWith(OnPremisesIdPrefix, StringComparison.Ordinal))
        {
            managerId = (await ResolveCloudUserAsync(managerId, cancellationToken).ConfigureAwait(false)).GraphId!;
        }

        var reference = new ReferenceUpdate { OdataId = $"https://graph.microsoft.com/v1.0/users/{managerId}" };
        await Call("set the manager", name, async () =>
        {
            await graph.Users[userGraphId].Manager.Ref.PutAsync(reference, cancellationToken: cancellationToken).ConfigureAwait(false);
            return true;
        }).ConfigureAwait(false);
    }

    /// <summary>The manager's AD account, for a synced user whose manager attribute lives in AD.</summary>
    private async Task<OnPremisesObject> ManagerInAdAsync(string managerId, CancellationToken cancellationToken)
    {
        var manager = await ResolveUserAsync(managerId, cancellationToken).ConfigureAwait(false);
        return manager.OnPremises
            ?? throw new DirectoryWriteException($"The manager, {manager.Name}, is cloud-only. A user synced from AD needs a manager that is in AD too.");
    }

    private IOnPremisesDirectory RequireActiveDirectory(string name) =>
        activeDirectory ?? throw new DirectoryWriteException(
            $"{name} is synced from on-premises AD, so the change must be made there, and the AD connection is turned off (ActiveDirectory:Enabled).");

    private sealed record UserTarget(string? GraphId, string Name, OnPremisesObject? OnPremises);

    private sealed record GroupTarget(string Name, OnPremisesObject? OnPremises);

    private async Task<UserTarget> ResolveUserAsync(string userId, CancellationToken cancellationToken)
    {
        if (userId.StartsWith(OnPremisesIdPrefix, StringComparison.Ordinal))
        {
            var sid = userId[OnPremisesIdPrefix.Length..];
            var synced = await FindBySidAsync(sid, cancellationToken).ConfigureAwait(false);
            return new UserTarget(synced?.Id, synced?.UserPrincipalName ?? sid, new OnPremisesObject(sid, synced?.OnPremisesDistinguishedName));
        }

        var user = await Call("look up the user", userId, async () =>
        {
            try
            {
                return await graph.Users[userId].GetAsync(r => r.QueryParameters.Select = UserFields, cancellationToken).ConfigureAwait(false);
            }
            catch (ODataError e) when (e.ResponseStatusCode == (int)HttpStatusCode.NotFound)
            {
                return null;
            }
        }).ConfigureAwait(false) ?? throw new DirectoryWriteException($"User {userId} not found.");

        var name = user.UserPrincipalName ?? user.DisplayName ?? userId;
        OnPremisesObject? onPrem = null;
        if (user.OnPremisesSyncEnabled == true)
        {
            onPrem = user.OnPremisesSecurityIdentifier is { Length: > 0 } sid
                ? new OnPremisesObject(sid, user.OnPremisesDistinguishedName)
                : throw new DirectoryWriteException($"{name} is synced from AD but Entra ID does not report its SID, so WinAdm cannot find it in AD.");
        }

        return new UserTarget(user.Id ?? userId, name, onPrem);
    }

    /// <summary>A user that must exist in Entra ID, for sessions, licenses and cloud groups.</summary>
    private async Task<UserTarget> ResolveCloudUserAsync(string userId, CancellationToken cancellationToken)
    {
        var target = await ResolveUserAsync(userId, cancellationToken).ConfigureAwait(false);
        return target.GraphId is not null
            ? target
            : throw new DirectoryWriteException(
                $"The account was created in AD and Entra Connect has not synced it to Entra ID yet (normally within 30 minutes). " +
                "Assign licenses and cloud groups after the next sync.");
    }

    private async Task<GraphUser?> FindBySidAsync(string sid, CancellationToken cancellationToken)
    {
        var escaped = sid.Replace("'", "''", StringComparison.Ordinal);
        var page = await Call("look up the user", sid, () => graph.Users.GetAsync(
            r =>
            {
                r.QueryParameters.Filter = $"onPremisesSecurityIdentifier eq '{escaped}'";
                r.QueryParameters.Select = UserFields;
            },
            cancellationToken)).ConfigureAwait(false);
        return page?.Value?.FirstOrDefault();
    }

    private async Task<GroupTarget> ResolveGroupAsync(string groupId, CancellationToken cancellationToken)
    {
        var group = await Call("look up the group", groupId, async () =>
        {
            try
            {
                return await graph.Groups[groupId].GetAsync(r => r.QueryParameters.Select = GroupFields, cancellationToken).ConfigureAwait(false);
            }
            catch (ODataError e) when (e.ResponseStatusCode == (int)HttpStatusCode.NotFound)
            {
                return null;
            }
        }).ConfigureAwait(false) ?? throw new DirectoryWriteException($"Group {groupId} not found.");

        var name = group.DisplayName ?? groupId;
        if (group.GroupTypes?.Contains("DynamicMembership", StringComparer.OrdinalIgnoreCase) == true)
        {
            throw new DirectoryWriteException($"{name} has dynamic membership. Its members follow a rule and cannot be added or removed by hand.");
        }

        if (group.OnPremisesSyncEnabled != true)
        {
            return new GroupTarget(name, null);
        }

        return group.OnPremisesSecurityIdentifier is { Length: > 0 } sid
            ? new GroupTarget(name, new OnPremisesObject(sid))
            : throw new DirectoryWriteException($"{name} is synced from AD but Entra ID does not report its SID, so WinAdm cannot find it in AD.");
    }

    /// <summary>Runs a Graph call and turns its errors into messages an admin can act on.</summary>
    private static async Task<T> Call<T>(string what, string target, Func<Task<T>> call)
    {
        try
        {
            return await call().ConfigureAwait(false);
        }
        catch (ODataError e)
        {
            throw Translate(e, what, target);
        }
    }

    private static async Task Call(string what, string target, Func<Task> call) =>
        await Call(what, target, async () =>
        {
            await call().ConfigureAwait(false);
            return true;
        }).ConfigureAwait(false);

    internal static DirectoryWriteException Translate(ODataError e, string what, string target)
    {
        var detail = e.Error?.Message ?? e.Message;
        return e.ResponseStatusCode switch
        {
            (int)HttpStatusCode.Forbidden => new DirectoryWriteException(
                $"You do not have permission to {what} for {target}. Check your Entra role (docs/permissions.md); " +
                $"Helpdesk and User Administrators cannot change users who hold admin roles. Graph said: {detail}"),
            (int)HttpStatusCode.Unauthorized => new DirectoryWriteException($"Your sign-in has expired or lacks consent. Sign in again. Graph said: {detail}"),
            _ => new DirectoryWriteException($"Could not {what} for {target}: {detail}"),
        };
    }

    private static string? Blank(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    /// <summary>Null leaves the property alone; empty clears it (sent as null).</summary>
    private static bool Apply(string? value, Action<string?> set)
    {
        if (value is null)
        {
            return false;
        }

        set(value.Length == 0 ? null : value);
        return true;
    }

    /// <summary>The local part of the UPN with only the characters Exchange allows in a mail nickname.</summary>
    internal static string MailNickname(string upn)
    {
        var local = upn.Split('@')[0];
        var cleaned = new string(local.Where(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '-' or '_').ToArray()).Trim('.');
        return cleaned.Length > 0 ? cleaned[..Math.Min(cleaned.Length, 64)] : "user";
    }
}
