using System.Net;
using Microsoft.Graph;
using Microsoft.Graph.Models;
using Microsoft.Graph.Models.ODataErrors;
using Microsoft.Kiota.Abstractions.Serialization;
using WinAdm.Core.Model;
using WinAdm.Core.Reports;
using CoreRiskLevel = WinAdm.Core.Reports.RiskLevel;
using GraphRiskLevel = Microsoft.Graph.Models.RiskLevel;
using GraphUser = Microsoft.Graph.Models.User;
using RoleAssignment = WinAdm.Core.Reports.RoleAssignment;
using DirectoryObject = Microsoft.Graph.Models.DirectoryObject;

namespace WinAdm.Graph;

/// <summary>
/// Reads the security overview and license data through Microsoft Graph. Each part degrades on its own: when the
/// technician lacks a role, a scope or the tenant lacks Entra ID P1/P2, that section is reported as unavailable
/// instead of failing the whole window. Scopes and roles are listed in docs/permissions.md.
/// </summary>
public sealed class GraphReportSource(GraphServiceClient graph) : ISecurityReportSource, ILicenseReportSource
{
    private const int PageSize = 999;

    internal static readonly string[] UserFields =
    [
        "id", "displayName", "userPrincipalName", "onPremisesSamAccountName", "mail", "department", "jobTitle",
        "accountEnabled", "onPremisesSyncEnabled", "lastPasswordChangeDateTime", "passwordPolicies", "assignedLicenses",
    ];

    /// <summary>signInActivity needs AuditLog.Read.All, a reports role and Entra ID P1, so it is asked for separately.</summary>
    internal static readonly string[] UserFieldsWithSignIn = [.. UserFields, "signInActivity"];

    public async Task<SecurityData> GetSecurityDataAsync(CancellationToken cancellationToken = default)
    {
        var unavailable = new List<UnavailableSection>();

        var usersTask = ReadUsersAsync(cancellationToken);
        var mfaTask = TryAsync(() => ReadAllAsync<UserRegistrationDetails, UserRegistrationDetailsCollectionResponse>(
            graph.Reports.AuthenticationMethods.UserRegistrationDetails.GetAsync(r => r.QueryParameters.Top = PageSize, cancellationToken), cancellationToken));
        var rolesTask = TryAsync(() => ReadRolesAsync(cancellationToken));
        var riskTask = TryAsync(() => ReadAllAsync<RiskDetection, RiskDetectionCollectionResponse>(
            graph.IdentityProtection.RiskDetections.GetAsync(
                r =>
                {
                    r.QueryParameters.Filter = $"detectedDateTime ge {DateTimeOffset.UtcNow.AddDays(-90):yyyy-MM-ddTHH:mm:ssZ}";
                    r.QueryParameters.Top = 500;
                },
                cancellationToken),
            cancellationToken));

        await Task.WhenAll(usersTask, mfaTask, rolesTask, riskTask).ConfigureAwait(false);

        var (users, signInsAvailable) = await usersTask.ConfigureAwait(false);
        if (!signInsAvailable)
        {
            unavailable.Add(new UnavailableSection(SecuritySection.Inactive, "Last sign-in needs Reports Reader (or Global Reader) and Entra ID P1."));
        }

        var (mfa, mfaError) = await mfaTask.ConfigureAwait(false);
        if (mfaError is not null)
        {
            unavailable.Add(new UnavailableSection(SecuritySection.Mfa, $"MFA registration could not be read: {mfaError}. Needs Reports Reader, Security Reader or Global Reader and Entra ID P1."));
        }

        var (roles, rolesError) = await rolesTask.ConfigureAwait(false);
        if (rolesError is not null)
        {
            unavailable.Add(new UnavailableSection(SecuritySection.PrivilegedRoles, $"Role assignments could not be read: {rolesError}."));
        }

        var (risks, riskError) = await riskTask.ConfigureAwait(false);
        if (riskError is not null)
        {
            unavailable.Add(new UnavailableSection(SecuritySection.RiskySignIns, $"Risky sign-ins could not be read: {riskError}. Needs Security Reader and Entra ID P2."));
        }

        var mfaById = (mfa ?? []).Where(m => m.Id is not null).ToDictionary(m => m.Id!, StringComparer.OrdinalIgnoreCase);
        var accounts = users.Select(u =>
        {
            mfaById.TryGetValue(u.Id ?? string.Empty, out var registration);
            return new AccountSecurityInfo(
                (UserSummary)GraphDirectoryProvider.ToSummary(u),
                LastSignIn(u),
                u.LastPasswordChangeDateTime,
                PasswordNeverExpires(u),
                HasMfa: mfaError is null ? registration?.IsMfaRegistered ?? false : null,
                MfaMethods: registration?.MethodsRegistered ?? []);
        }).ToList();

        var riskySignIns = (risks ?? [])
            .Where(r => r.Activity == ActivityType.Signin)
            .Select(ToRiskySignIn)
            .ToList();

        return new SecurityData(accounts, roles ?? [], riskySignIns, unavailable);
    }

    public async Task<LicenseData> GetLicenseDataAsync(CancellationToken cancellationToken = default)
    {
        var skusTask = graph.SubscribedSkus.GetAsync(cancellationToken: cancellationToken);
        var usersTask = ReadUsersAsync(cancellationToken);
        await Task.WhenAll(skusTask, usersTask).ConfigureAwait(false);

        var licenses = ((await skusTask.ConfigureAwait(false))?.Value ?? [])
            .Where(s => s.SkuId is not null)
            .Select(s => new SubscribedLicense(
                s.SkuId!.Value.ToString(),
                s.SkuPartNumber ?? string.Empty,
                FriendlySkuName(s.SkuPartNumber),
                s.PrepaidUnits?.Enabled ?? 0,
                s.ConsumedUnits ?? 0))
            .ToList();

        var (users, signInsAvailable) = await usersTask.ConfigureAwait(false);
        var licensed = users
            .Where(u => u.AssignedLicenses is { Count: > 0 })
            .Select(u => new LicensedUser(
                (UserSummary)GraphDirectoryProvider.ToSummary(u),
                LastSignIn(u),
                [.. u.AssignedLicenses!.Where(l => l.SkuId is not null).Select(l => l.SkuId!.Value.ToString())]))
            .ToList();

        return new LicenseData(licenses, licensed, signInsAvailable);
    }

    /// <summary>All users, with signInActivity when the technician may read it.</summary>
    private async Task<(IReadOnlyList<GraphUser> Users, bool SignInsAvailable)> ReadUsersAsync(CancellationToken cancellationToken)
    {
        try
        {
            return (await ReadAllAsync<GraphUser, UserCollectionResponse>(
                graph.Users.GetAsync(r => { r.QueryParameters.Select = UserFieldsWithSignIn; r.QueryParameters.Top = PageSize; }, cancellationToken),
                cancellationToken).ConfigureAwait(false), true);
        }
        catch (ODataError e) when (IsAccessProblem(e))
        {
            return (await ReadAllAsync<GraphUser, UserCollectionResponse>(
                graph.Users.GetAsync(r => { r.QueryParameters.Select = UserFields; r.QueryParameters.Top = PageSize; }, cancellationToken),
                cancellationToken).ConfigureAwait(false), false);
        }
    }

    /// <summary>Active assignments, plus PIM-eligible ones when the tenant has Entra ID P2.</summary>
    private async Task<IReadOnlyList<RoleAssignment>> ReadRolesAsync(CancellationToken cancellationToken)
    {
        var definitions = ReadAllAsync<UnifiedRoleDefinition, UnifiedRoleDefinitionCollectionResponse>(
            graph.RoleManagement.Directory.RoleDefinitions.GetAsync(r => r.QueryParameters.Select = ["id", "displayName", "templateId"], cancellationToken),
            cancellationToken);
        var active = ReadAllAsync<UnifiedRoleAssignment, UnifiedRoleAssignmentCollectionResponse>(
            graph.RoleManagement.Directory.RoleAssignments.GetAsync(r => r.QueryParameters.Expand = ["principal"], cancellationToken),
            cancellationToken);
        var eligible = TryAsync(() => ReadAllAsync<UnifiedRoleEligibilitySchedule, UnifiedRoleEligibilityScheduleCollectionResponse>(
            graph.RoleManagement.Directory.RoleEligibilitySchedules.GetAsync(r => r.QueryParameters.Expand = ["principal"], cancellationToken),
            cancellationToken));

        await Task.WhenAll(definitions, active, eligible).ConfigureAwait(false);

        var names = (await definitions.ConfigureAwait(false))
            .Where(d => d.Id is not null)
            .ToDictionary(d => d.Id!, d => (Name: d.DisplayName ?? d.Id!, Template: d.TemplateId ?? d.Id!), StringComparer.OrdinalIgnoreCase);

        RoleAssignment Map(string? principalId, string? roleDefinitionId, DirectoryObject? principal, RoleAssignmentType type)
        {
            var role = names.TryGetValue(roleDefinitionId ?? string.Empty, out var found)
                ? found
                : (Name: roleDefinitionId ?? "Unknown role", Template: roleDefinitionId ?? string.Empty);
            var (name, upn, kind) = principal switch
            {
                GraphUser u => (u.DisplayName ?? u.UserPrincipalName ?? principalId, u.UserPrincipalName, "User"),
                Group g => (g.DisplayName ?? principalId, null, "Group"),
                ServicePrincipal sp => (sp.DisplayName ?? principalId, null, "ServicePrincipal"),
                _ => (principalId, null, "Unknown"),
            };
            return new RoleAssignment(principalId ?? string.Empty, name ?? string.Empty, upn, kind, role.Template, role.Name, type);
        }

        var result = (await active.ConfigureAwait(false))
            .Select(a => Map(a.PrincipalId, a.RoleDefinitionId, a.Principal, RoleAssignmentType.Active))
            .ToList();
        var (eligibleItems, _) = await eligible.ConfigureAwait(false);
        result.AddRange((eligibleItems ?? []).Select(e => Map(e.PrincipalId, e.RoleDefinitionId, e.Principal, RoleAssignmentType.Eligible)));
        return result;
    }

    internal static DateTimeOffset? LastSignIn(GraphUser u) =>
        u.SignInActivity?.LastSuccessfulSignInDateTime ?? u.SignInActivity?.LastSignInDateTime ?? u.SignInActivity?.LastNonInteractiveSignInDateTime;

    internal static bool PasswordNeverExpires(GraphUser u) =>
        u.PasswordPolicies?.Contains("DisablePasswordExpiration", StringComparison.OrdinalIgnoreCase) == true;

    internal static RiskySignIn ToRiskySignIn(RiskDetection r) => new(
        r.UserId ?? string.Empty,
        r.UserDisplayName ?? r.UserPrincipalName ?? string.Empty,
        r.UserPrincipalName ?? string.Empty,
        r.DetectedDateTime ?? DateTimeOffset.MinValue,
        r.RiskLevel switch
        {
            GraphRiskLevel.High => CoreRiskLevel.High,
            GraphRiskLevel.Medium => CoreRiskLevel.Medium,
            GraphRiskLevel.Low => CoreRiskLevel.Low,
            _ => CoreRiskLevel.None,
        },
        r.RiskEventType ?? "unknown",
        r.IpAddress,
        r.Location is { } l ? string.Join(", ", new[] { l.City, l.CountryOrRegion }.Where(p => !string.IsNullOrWhiteSpace(p))) : null,
        r.RiskState?.ToString() ?? "Unknown");

    /// <summary>Names for common SKUs. subscribedSkus only returns the part number.</summary>
    internal static string FriendlySkuName(string? partNumber) => partNumber?.ToUpperInvariant() switch
    {
        "SPE_E3" => "Microsoft 365 E3",
        "SPE_E5" => "Microsoft 365 E5",
        "SPE_F1" => "Microsoft 365 F3",
        "ENTERPRISEPACK" => "Office 365 E3",
        "ENTERPRISEPREMIUM" => "Office 365 E5",
        "EMS" => "Enterprise Mobility + Security E3",
        "EMSPREMIUM" => "Enterprise Mobility + Security E5",
        "O365_BUSINESS_ESSENTIALS" => "Microsoft 365 Business Basic",
        "O365_BUSINESS_PREMIUM" => "Microsoft 365 Business Standard",
        "SPB" => "Microsoft 365 Business Premium",
        "AAD_PREMIUM" => "Microsoft Entra ID P1",
        "AAD_PREMIUM_P2" => "Microsoft Entra ID P2",
        "FLOW_FREE" => "Power Automate Free",
        "POWER_BI_STANDARD" => "Power BI (free)",
        null or "" => "Unknown",
        _ => partNumber,
    };

    private static bool IsAccessProblem(ODataError e) =>
        e.ResponseStatusCode is (int)HttpStatusCode.Forbidden or (int)HttpStatusCode.Unauthorized;

    /// <summary>Runs one read and turns a permission or licensing refusal into a message instead of an exception.</summary>
    private static async Task<(T? Value, string? Error)> TryAsync<T>(Func<Task<T>> read)
        where T : class
    {
        try
        {
            return (await read().ConfigureAwait(false), null);
        }
        catch (ODataError e) when (IsAccessProblem(e) || e.ResponseStatusCode == (int)HttpStatusCode.BadRequest)
        {
            // 400 is what Graph returns for some premium-only endpoints in tenants without the license.
            return (null, e.Error?.Message ?? e.Message);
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
