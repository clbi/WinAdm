using WinAdm.Core.Model;
using WinAdm.Core.Reports;

namespace WinAdm.Core.Tests.Reports;

public class SecurityOverviewAnalyzerTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 18, 12, 0, 0, TimeSpan.Zero);
    private const string GlobalAdmin = "62e90394-69f5-4237-9190-012177145e10";
    private const string GlobalReader = "f2ef992c-3afb-46b9-b7cf-a126ee74c451";

    private static UserSummary User(string id, bool enabled = true) =>
        new(id, $"User {id}", DirectorySource.EntraId, $"{id}@contoso.com", null, null, "IT", null, enabled);

    private static AccountSecurityInfo Account(string id, int? daysSinceSignIn = 1, bool? mfa = true, int passwordAge = 10, bool neverExpires = false, bool enabled = true) =>
        new(User(id, enabled), daysSinceSignIn is { } d ? Now.AddDays(-d) : null, Now.AddDays(-passwordAge), neverExpires, mfa, mfa == true ? ["Microsoft Authenticator"] : []);

    private static SecurityData Data(IReadOnlyList<AccountSecurityInfo> accounts, IReadOnlyList<RoleAssignment>? roles = null, IReadOnlyList<RiskySignIn>? risky = null, IReadOnlyList<UnavailableSection>? unavailable = null) =>
        new(accounts, roles ?? [], risky ?? [], unavailable ?? []);

    [Fact]
    public void Lists_enabled_accounts_without_mfa_and_ignores_disabled_ones()
    {
        var overview = SecurityOverviewAnalyzer.Analyze(
            Data([Account("a"), Account("b", mfa: false), Account("c", mfa: false, enabled: false)]), SecurityPolicy.Default, Now);

        Assert.Equal(["b"], overview.WithoutMfa.Select(a => a.User.Id));
        Assert.Equal(2, overview.EnabledAccounts);
        Assert.Equal(0.5, overview.MfaCoverage);
    }

    [Fact]
    public void Inactive_means_no_sign_in_within_threshold_or_never_signed_in()
    {
        var overview = SecurityOverviewAnalyzer.Analyze(
            Data([Account("recent", 89), Account("old", 91), Account("never", null), Account("disabled", 400, enabled: false)]), SecurityPolicy.Default, Now);

        Assert.Equal(["never", "old"], overview.Inactive.Select(a => a.User.Id));
        Assert.Null(overview.Inactive[0].DaysSinceSignIn);
        Assert.Equal(91, overview.Inactive[1].DaysSinceSignIn);
    }

    [Fact]
    public void Expired_passwords_skip_accounts_that_never_expire()
    {
        var overview = SecurityOverviewAnalyzer.Analyze(
            Data([Account("fresh", passwordAge: 30), Account("stale", passwordAge: 120), Account("svc", passwordAge: 900, neverExpires: true)]),
            new SecurityPolicy(PasswordMaxAgeDays: 90), Now);

        var expired = Assert.Single(overview.ExpiredPasswords);
        Assert.Equal("stale", expired.User.Id);
        Assert.Equal(120, expired.AgeDays);
    }

    [Fact]
    public void Highly_privileged_holders_without_mfa_or_inactive_come_first()
    {
        var roles = new[]
        {
            new RoleAssignment("reader", "User reader", "reader@contoso.com", "User", GlobalReader, "Global Reader", RoleAssignmentType.Active),
            new RoleAssignment("ok", "User ok", "ok@contoso.com", "User", GlobalAdmin, "Global Administrator", RoleAssignmentType.Active),
            new RoleAssignment("nomfa", "User nomfa", "nomfa@contoso.com", "User", GlobalAdmin, "Global Administrator", RoleAssignmentType.Eligible),
        };
        var overview = SecurityOverviewAnalyzer.Analyze(
            Data([Account("reader", mfa: false), Account("ok"), Account("nomfa", mfa: false)], roles), SecurityPolicy.Default, Now);

        Assert.Equal(["nomfa", "ok", "reader"], overview.Privileged.Select(p => p.Assignment.PrincipalId));
        Assert.True(overview.Privileged[0].NeedsAttention);
        Assert.False(overview.Privileged[1].NeedsAttention);
        Assert.False(overview.Privileged[2].HighlyPrivileged);
        Assert.False(overview.Privileged[2].NeedsAttention); // A reader role without MFA is shown, not flagged.
    }

    [Fact]
    public void Risky_sign_ins_are_limited_to_the_window_and_sorted_by_level()
    {
        RiskySignIn Risk(string id, int daysAgo, RiskLevel level) => new(id, id, id, Now.AddDays(-daysAgo), level, "anonymizedIPAddress", null, null, "atRisk");
        var overview = SecurityOverviewAnalyzer.Analyze(
            Data([], risky: [Risk("low", 1, RiskLevel.Low), Risk("high", 5, RiskLevel.High), Risk("old", 45, RiskLevel.High)]), SecurityPolicy.Default, Now);

        Assert.Equal(["high", "low"], overview.RiskySignIns.Select(r => r.UserId));
    }

    [Fact]
    public void Unreadable_sections_produce_no_findings_instead_of_false_alarms()
    {
        var overview = SecurityOverviewAnalyzer.Analyze(
            Data([Account("a", null, mfa: null)], unavailable: [new(SecuritySection.Mfa, "no role"), new(SecuritySection.Inactive, "no P1")]),
            SecurityPolicy.Default, Now);

        Assert.Empty(overview.WithoutMfa);
        Assert.Empty(overview.Inactive);
        Assert.Null(overview.MfaCoverage);
        Assert.Equal(2, overview.Unavailable.Count);
    }
}
