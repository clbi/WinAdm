using System.Net;
using Microsoft.Graph;
using Microsoft.Graph.Models;
using Microsoft.Graph.Models.ODataErrors;
using Microsoft.Kiota.Abstractions.Serialization;
using WinAdm.Core.Abstractions;
using WinAdm.Core.Model;
using DirectoryObject = WinAdm.Core.Model.DirectoryObject;
using DirectoryObjectBase = Microsoft.Graph.Models.DirectoryObject;
using GraphDevice = Microsoft.Graph.Models.Device;
using GraphGroup = Microsoft.Graph.Models.Group;
using GraphUser = Microsoft.Graph.Models.User;
using GroupType = WinAdm.Core.Model.GroupType;

namespace WinAdm.Graph;

/// <summary>
/// Reads Entra ID through Microsoft Graph with the technician's delegated token.
/// Scopes and roles per field are listed in docs/permissions.md. Anything the technician may not read
/// (403) is left empty instead of failing the whole user card. When an AD connection is given, the lockout state of
/// synced users is read from AD, since Entra ID does not know it.
/// </summary>
public sealed class GraphDirectoryProvider(GraphServiceClient graph, IOnPremisesDirectory? activeDirectory = null) : IDirectoryProvider
{
    private const int PageSize = 999;

    internal static readonly string[] UserListFields =
        ["id", "displayName", "userPrincipalName", "onPremisesSamAccountName", "mail", "department", "jobTitle", "accountEnabled", "onPremisesSyncEnabled"];

    internal static readonly string[] UserDetailFields =
    [
        .. UserListFields, "officeLocation", "mobilePhone", "lastPasswordChangeDateTime",
        "onPremisesDistinguishedName", "onPremisesProvisioningErrors", "onPremisesSecurityIdentifier",
    ];

    internal static readonly string[] GroupFields =
        ["id", "displayName", "groupTypes", "securityEnabled", "mailEnabled", "mail", "description", "onPremisesSyncEnabled"];

    internal static readonly string[] DeviceFields =
        ["id", "displayName", "operatingSystem", "isCompliant", "approximateLastSignInDateTime", "onPremisesSyncEnabled"];

    public async Task<IReadOnlyList<DirectoryObject>> LoadAllAsync(CancellationToken cancellationToken = default)
    {
        var users = ReadAllAsync<GraphUser, UserCollectionResponse>(
            graph.Users.GetAsync(r => { r.QueryParameters.Select = UserListFields; r.QueryParameters.Top = PageSize; }, cancellationToken),
            cancellationToken);
        var groups = ReadAllAsync<GraphGroup, GroupCollectionResponse>(
            graph.Groups.GetAsync(r => { r.QueryParameters.Select = GroupFields; r.QueryParameters.Top = PageSize; }, cancellationToken),
            cancellationToken);
        var devices = ReadAllAsync<GraphDevice, DeviceCollectionResponse>(
            graph.Devices.GetAsync(r => { r.QueryParameters.Select = DeviceFields; r.QueryParameters.Top = PageSize; }, cancellationToken),
            cancellationToken);

        await Task.WhenAll(users, groups, devices).ConfigureAwait(false);

        return
        [
            .. (await users.ConfigureAwait(false)).Select(ToSummary),
            .. (await groups.ConfigureAwait(false)).Select(ToSummary),
            .. (await devices.ConfigureAwait(false)).Select(ToSummary),
        ];
    }

    public async Task<UserDetails?> GetUserDetailsAsync(string userId, CancellationToken cancellationToken = default)
    {
        GraphUser? user;
        try
        {
            user = await graph.Users[userId].GetAsync(
                r =>
                {
                    r.QueryParameters.Select = UserDetailFields;
                    r.QueryParameters.Expand = ["manager($select=displayName)"];
                },
                cancellationToken).ConfigureAwait(false);
        }
        catch (ODataError e) when (e.ResponseStatusCode == (int)HttpStatusCode.NotFound)
        {
            return null;
        }

        if (user is null)
        {
            return null;
        }

        var memberOf = OrEmpty(() => ReadAllAsync<DirectoryObjectBase, DirectoryObjectCollectionResponse>(
            graph.Users[userId].MemberOf.GetAsync(r => r.QueryParameters.Top = PageSize, cancellationToken), cancellationToken));
        var licenses = OrEmpty(() => ReadAllAsync<LicenseDetails, LicenseDetailsCollectionResponse>(
            graph.Users[userId].LicenseDetails.GetAsync(cancellationToken: cancellationToken), cancellationToken));
        var methods = OrEmpty(() => ReadAllAsync<AuthenticationMethod, AuthenticationMethodCollectionResponse>(
            graph.Users[userId].Authentication.Methods.GetAsync(cancellationToken: cancellationToken), cancellationToken));
        var devices = OrEmpty(() => ReadAllAsync<DirectoryObjectBase, DirectoryObjectCollectionResponse>(
            graph.Users[userId].RegisteredDevices.GetAsync(r => r.QueryParameters.Top = PageSize, cancellationToken), cancellationToken));
        var lastSignIn = GetLastSignInAsync(userId, cancellationToken);
        var lockedOut = activeDirectory is not null && user.OnPremisesSyncEnabled == true && user.OnPremisesSecurityIdentifier is { Length: > 0 } sid
            ? activeDirectory.IsLockedOutAsync(new OnPremisesObject(sid, user.OnPremisesDistinguishedName), cancellationToken)
            : Task.FromResult<bool?>(null);

        await Task.WhenAll(memberOf, licenses, methods, devices, lastSignIn, lockedOut).ConfigureAwait(false);

        var summary = (UserSummary)ToSummary(user);
        return new UserDetails(
            summary,
            DistinguishedName: user.OnPremisesDistinguishedName,
            Manager: (user.Manager as GraphUser)?.DisplayName,
            Office: user.OfficeLocation,
            MobilePhone: user.MobilePhone,
            LockedOut: await lockedOut.ConfigureAwait(false) ?? false, // Entra smart lockout is not readable through Graph; AD lockout is.
            PasswordLastSet: user.LastPasswordChangeDateTime,
            LastSignIn: await lastSignIn.ConfigureAwait(false),
            SyncStatus: ToSyncStatus(user),
            Groups: [.. (await memberOf.ConfigureAwait(false)).OfType<GraphGroup>().Select(g => (GroupSummary)ToSummary(g)).OrderBy(g => g.DisplayName, StringComparer.CurrentCultureIgnoreCase)],
            Licenses: [.. (await licenses.ConfigureAwait(false)).Select(l => new Core.Model.License(l.SkuId?.ToString() ?? string.Empty, l.SkuPartNumber ?? "Unknown"))],
            MfaMethods: [.. (await methods.ConfigureAwait(false)).Select(ToMfaMethod).OfType<MfaMethod>()],
            Mailbox: null, // Exchange Online has its own connector.
            Devices: [.. (await devices.ConfigureAwait(false)).OfType<GraphDevice>().Select(d => (DeviceSummary)ToSummary(d))]);
    }

    private async Task<DateTimeOffset?> GetLastSignInAsync(string userId, CancellationToken cancellationToken)
    {
        try
        {
            // Separate call: signInActivity needs AuditLog.Read.All, a reports role and Entra ID P1, and returns 403 otherwise.
            var user = await graph.Users[userId].GetAsync(r => r.QueryParameters.Select = ["id", "signInActivity"], cancellationToken).ConfigureAwait(false);
            return user?.SignInActivity?.LastSuccessfulSignInDateTime ?? user?.SignInActivity?.LastSignInDateTime;
        }
        catch (ODataError e) when (IsAccessProblem(e))
        {
            return null;
        }
    }

    internal static DirectoryObject ToSummary(GraphUser u) => new UserSummary(
        u.Id ?? string.Empty,
        u.DisplayName ?? u.UserPrincipalName ?? string.Empty,
        ToSource(u.OnPremisesSyncEnabled),
        u.UserPrincipalName ?? string.Empty,
        u.OnPremisesSamAccountName,
        u.Mail,
        u.Department,
        u.JobTitle,
        u.AccountEnabled ?? true);

    internal static DirectoryObject ToSummary(GraphGroup g) => new GroupSummary(
        g.Id ?? string.Empty,
        g.DisplayName ?? string.Empty,
        ToSource(g.OnPremisesSyncEnabled),
        ToGroupType(g),
        g.Mail,
        g.Description,
        MemberCount: null);

    internal static DirectoryObject ToSummary(GraphDevice d) => new DeviceSummary(
        d.Id ?? string.Empty,
        d.DisplayName ?? string.Empty,
        ToSource(d.OnPremisesSyncEnabled),
        d.OperatingSystem ?? "Unknown",
        PrimaryUserUpn: null,
        d.IsCompliant ?? false,
        d.ApproximateLastSignInDateTime);

    internal static GroupType ToGroupType(GraphGroup g) =>
        g.GroupTypes?.Contains("Unified", StringComparer.OrdinalIgnoreCase) == true ? GroupType.Microsoft365
        : g.SecurityEnabled == true ? GroupType.Security
        : GroupType.Distribution;

    internal static DirectorySource ToSource(bool? onPremisesSyncEnabled) =>
        onPremisesSyncEnabled == true ? DirectorySource.Hybrid : DirectorySource.EntraId;

    internal static SyncStatus ToSyncStatus(GraphUser u) =>
        u.OnPremisesSyncEnabled != true ? SyncStatus.CloudOnly
        : u.OnPremisesProvisioningErrors is { Count: > 0 } ? SyncStatus.SyncError
        : SyncStatus.InSync;

    internal static MfaMethod? ToMfaMethod(AuthenticationMethod m) => m switch
    {
        PasswordAuthenticationMethod => null, // Not a second factor.
        MicrosoftAuthenticatorAuthenticationMethod a => new MfaMethod("Microsoft Authenticator", a.DisplayName),
        PhoneAuthenticationMethod p => new MfaMethod("Phone", Join(p.PhoneType?.ToString(), p.PhoneNumber)),
        Fido2AuthenticationMethod f => new MfaMethod("FIDO2 security key", f.DisplayName ?? f.Model),
        WindowsHelloForBusinessAuthenticationMethod w => new MfaMethod("Windows Hello for Business", w.DisplayName),
        SoftwareOathAuthenticationMethod => new MfaMethod("Authenticator app (OATH)", null),
        EmailAuthenticationMethod e => new MfaMethod("Email", e.EmailAddress),
        TemporaryAccessPassAuthenticationMethod => new MfaMethod("Temporary Access Pass", null),
        PlatformCredentialAuthenticationMethod pc => new MfaMethod("Platform credential", pc.DisplayName),
        _ => new MfaMethod(Humanize(m.OdataType), null),
    };

    private static string? Join(params string?[] parts)
    {
        var present = parts.Where(p => !string.IsNullOrWhiteSpace(p)).ToArray();
        return present.Length == 0 ? null : string.Join(" ", present);
    }

    private static string Humanize(string? odataType) =>
        odataType?.Replace("#microsoft.graph.", string.Empty, StringComparison.Ordinal).Replace("AuthenticationMethod", string.Empty, StringComparison.Ordinal) is { Length: > 0 } name
            ? name
            : "Other";

    private static bool IsAccessProblem(ODataError e) =>
        e.ResponseStatusCode is (int)HttpStatusCode.Forbidden or (int)HttpStatusCode.Unauthorized;

    private static async Task<IReadOnlyList<T>> OrEmpty<T>(Func<Task<IReadOnlyList<T>>> read)
    {
        try
        {
            return await read().ConfigureAwait(false);
        }
        catch (ODataError e) when (IsAccessProblem(e))
        {
            return [];
        }
    }

    private async Task<IReadOnlyList<TItem>> ReadAllAsync<TItem, TPage>(Task<TPage?> firstPage, CancellationToken cancellationToken)
        where TPage : BaseCollectionPaginationCountResponse, IParsable, IAdditionalDataHolder, new()
    {
        var page = await firstPage.ConfigureAwait(false);
        var items = new List<TItem>();
        if (page is null)
        {
            return items;
        }

        var iterator = PageIterator<TItem, TPage>.CreatePageIterator(graph, page, item =>
        {
            items.Add(item);
            return true;
        });
        await iterator.IterateAsync(cancellationToken).ConfigureAwait(false);
        return items;
    }
}
