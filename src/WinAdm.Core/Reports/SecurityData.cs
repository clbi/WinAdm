using WinAdm.Core.Model;

namespace WinAdm.Core.Reports;

/// <summary>Sign-in, password and MFA facts about one account, as read from the directory.</summary>
/// <param name="HasMfa">Null when the MFA registration could not be read.</param>
/// <param name="PasswordNeverExpires">True when the account is excluded from password expiry.</param>
public sealed record AccountSecurityInfo(
    UserSummary User,
    DateTimeOffset? LastSignIn,
    DateTimeOffset? PasswordLastSet,
    bool PasswordNeverExpires,
    bool? HasMfa,
    IReadOnlyList<string> MfaMethods);

public enum RoleAssignmentType
{
    /// <summary>The role is held all the time.</summary>
    Active,

    /// <summary>The role can be activated through Privileged Identity Management.</summary>
    Eligible,
}

/// <summary>One directory role held by one principal (user, group or service principal).</summary>
public sealed record RoleAssignment(
    string PrincipalId,
    string PrincipalName,
    string? PrincipalUpn,
    string PrincipalType,
    string RoleTemplateId,
    string RoleName,
    RoleAssignmentType Type);

public enum RiskLevel
{
    None,
    Low,
    Medium,
    High,
}

/// <summary>A sign-in that Entra ID Protection flagged as risky.</summary>
public sealed record RiskySignIn(
    string UserId,
    string UserDisplayName,
    string UserPrincipalName,
    DateTimeOffset DetectedAt,
    RiskLevel Level,
    string RiskType,
    string? IpAddress,
    string? Location,
    string RiskState);

/// <summary>A part of the overview that could not be read, and why (missing role, scope or Entra ID license).</summary>
public sealed record UnavailableSection(SecuritySection Section, string Reason);

public enum SecuritySection
{
    Mfa,
    Inactive,
    PrivilegedRoles,
    Passwords,
    RiskySignIns,
}

/// <summary>Everything the security overview is computed from. Read once, analysed in <see cref="SecurityOverviewAnalyzer"/>.</summary>
public sealed record SecurityData(
    IReadOnlyList<AccountSecurityInfo> Accounts,
    IReadOnlyList<RoleAssignment> RoleAssignments,
    IReadOnlyList<RiskySignIn> RiskySignIns,
    IReadOnlyList<UnavailableSection> Unavailable)
{
    /// <summary>The moment the data describes. Null means now; the demo sets its fixed reference date so ages stay stable.</summary>
    public DateTimeOffset? AsOf { get; init; }
}

/// <summary>Reads the raw facts behind the security overview. Demo and Graph have one implementation each.</summary>
public interface ISecurityReportSource
{
    Task<SecurityData> GetSecurityDataAsync(CancellationToken cancellationToken = default);
}
