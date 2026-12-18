using WinAdm.Core.Model;

namespace WinAdm.Core.Reports;

/// <summary>The thresholds the overview flags accounts against. Organizations tune them in the window.</summary>
/// <param name="InactiveAfterDays">An enabled account with no sign-in for this many days counts as inactive.</param>
/// <param name="PasswordMaxAgeDays">A password older than this counts as expired, unless it is set never to expire.</param>
/// <param name="RiskySignInDays">How far back risky sign-ins are shown.</param>
public sealed record SecurityPolicy(int InactiveAfterDays = 90, int PasswordMaxAgeDays = 90, int RiskySignInDays = 30)
{
    public static SecurityPolicy Default { get; } = new();
}

public sealed record InactiveAccount(UserSummary User, DateTimeOffset? LastSignIn, int? DaysSinceSignIn);

public sealed record ExpiredPassword(UserSummary User, DateTimeOffset PasswordLastSet, int AgeDays);

/// <summary>A role holder, with the extra risk that they lack MFA or have not signed in for a long time.</summary>
public sealed record PrivilegedAssignment(RoleAssignment Assignment, bool HighlyPrivileged, bool? HasMfa, bool Inactive)
{
    public bool NeedsAttention => HighlyPrivileged && (HasMfa == false || Inactive);
}

/// <summary>The result shown in the security overview window.</summary>
public sealed record SecurityOverview(
    IReadOnlyList<AccountSecurityInfo> WithoutMfa,
    IReadOnlyList<InactiveAccount> Inactive,
    IReadOnlyList<PrivilegedAssignment> Privileged,
    IReadOnlyList<ExpiredPassword> ExpiredPasswords,
    IReadOnlyList<RiskySignIn> RiskySignIns,
    IReadOnlyList<UnavailableSection> Unavailable,
    int EnabledAccounts)
{
    /// <summary>Share of enabled accounts with MFA registered, 0–1. Null when MFA could not be read.</summary>
    public double? MfaCoverage { get; init; }
}

/// <summary>Turns <see cref="SecurityData"/> into findings. Pure, so it is tested without any directory.</summary>
public static class SecurityOverviewAnalyzer
{
    /// <summary>
    /// Built-in Entra roles Microsoft marks as privileged, by role template ID. These roles can change security
    /// settings, credentials or other admins and are flagged harder than read-only and workload roles.
    /// </summary>
    public static readonly IReadOnlySet<string> HighlyPrivilegedRoles = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "62e90394-69f5-4237-9190-012177145e10", // Global Administrator
        "e8611ab8-c189-46e8-94e1-60213ab1f814", // Privileged Role Administrator
        "7be44c8a-adaf-4e2a-84d6-ab2649e08a13", // Privileged Authentication Administrator
        "194ae4cb-b126-40b2-bd5b-6091b380977d", // Security Administrator
        "9b895d92-2cd3-44c7-9d02-a6ac2d5ea5c3", // Application Administrator
        "158c047a-c907-4556-b7ef-446551a6b5f7", // Cloud Application Administrator
        "b1be1c3e-b65d-4f19-8427-f6fa0d97feb9", // Conditional Access Administrator
        "29232cdf-9323-42fd-ade2-1d097af3e4de", // Exchange Administrator
        "f28a1f50-f6e7-4571-818b-6a12f2af6b6c", // SharePoint Administrator
        "fe930be7-5e62-47db-91af-98c3a49a38b1", // User Administrator
        "c4e39bd9-1100-46d3-8c65-fb160da0071f", // Authentication Administrator
        "729827e3-9c14-49f7-bb1b-9608f156bbb8", // Helpdesk Administrator
        "8ac3fc64-6eca-42ea-9e69-59f4c7b60eb2", // Hybrid Identity Administrator
        "3a2c62db-5318-420d-8d74-23affee5d9d5", // Intune Administrator
    };

    public static SecurityOverview Analyze(SecurityData data, SecurityPolicy policy, DateTimeOffset now)
    {
        var enabled = data.Accounts.Where(a => a.User.Enabled).ToList();
        var byId = data.Accounts.ToDictionary(a => a.User.Id, StringComparer.OrdinalIgnoreCase);
        var signInsReadable = !IsUnavailable(data, SecuritySection.Inactive);
        var mfaReadable = !IsUnavailable(data, SecuritySection.Mfa);

        var withoutMfa = mfaReadable
            ? enabled.Where(a => a.HasMfa == false).OrderBy(a => a.User.DisplayName, StringComparer.CurrentCultureIgnoreCase).ToList()
            : [];

        var inactive = signInsReadable
            ? enabled
                .Where(a => IsInactive(a, policy, now))
                .Select(a => new InactiveAccount(a.User, a.LastSignIn, a.LastSignIn is { } s ? (int)(now - s).TotalDays : null))
                .OrderByDescending(a => a.DaysSinceSignIn ?? int.MaxValue)
                .ToList()
            : [];

        var expired = enabled
            .Where(a => !a.PasswordNeverExpires && a.PasswordLastSet is { } set && (now - set).TotalDays > policy.PasswordMaxAgeDays)
            .Select(a => new ExpiredPassword(a.User, a.PasswordLastSet!.Value, (int)(now - a.PasswordLastSet!.Value).TotalDays))
            .OrderByDescending(e => e.AgeDays)
            .ToList();

        var privileged = data.RoleAssignments
            .Select(r =>
            {
                byId.TryGetValue(r.PrincipalId, out var account);
                var isInactive = signInsReadable && account is not null && account.User.Enabled && IsInactive(account, policy, now);
                return new PrivilegedAssignment(r, HighlyPrivilegedRoles.Contains(r.RoleTemplateId), mfaReadable ? account?.HasMfa : null, isInactive);
            })
            .OrderByDescending(p => p.NeedsAttention)
            .ThenByDescending(p => p.HighlyPrivileged)
            .ThenBy(p => p.Assignment.RoleName, StringComparer.CurrentCultureIgnoreCase)
            .ThenBy(p => p.Assignment.PrincipalName, StringComparer.CurrentCultureIgnoreCase)
            .ToList();

        var since = now.AddDays(-policy.RiskySignInDays);
        var risky = data.RiskySignIns
            .Where(r => r.DetectedAt >= since)
            .OrderByDescending(r => r.Level)
            .ThenByDescending(r => r.DetectedAt)
            .ToList();

        double? coverage = mfaReadable && enabled.Count > 0 ? enabled.Count(a => a.HasMfa == true) / (double)enabled.Count : null;
        return new SecurityOverview(withoutMfa, inactive, privileged, expired, risky, data.Unavailable, enabled.Count) { MfaCoverage = coverage };
    }

    private static bool IsInactive(AccountSecurityInfo account, SecurityPolicy policy, DateTimeOffset now) =>
        account.LastSignIn is not { } last || (now - last).TotalDays > policy.InactiveAfterDays;

    private static bool IsUnavailable(SecurityData data, SecuritySection section) => data.Unavailable.Any(u => u.Section == section);
}
