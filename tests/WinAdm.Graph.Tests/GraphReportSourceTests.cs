using WinAdm.Core.Reports;

namespace WinAdm.Graph.Tests;

public class GraphReportSourceTests
{
    private static readonly string SignInSelect = "/v1.0/users?select=" + string.Join(",", GraphReportSource.UserFieldsWithSignIn);

    private const string Users = """
        { "value": [
            { "id": "u1", "displayName": "Anna Admin", "userPrincipalName": "anna@contoso.com", "accountEnabled": true,
              "lastPasswordChangeDateTime": "2026-06-01T00:00:00Z", "passwordPolicies": "None",
              "assignedLicenses": [ { "skuId": "05e9a617-0261-4cee-bb44-138d3ef5d965", "disabledPlans": [] } ],
              "signInActivity": { "lastSuccessfulSignInDateTime": "2026-12-17T08:00:00Z" } },
            { "id": "u2", "displayName": "Bo Gone", "userPrincipalName": "bo@contoso.com", "accountEnabled": false,
              "passwordPolicies": "DisablePasswordExpiration",
              "assignedLicenses": [ { "skuId": "05e9a617-0261-4cee-bb44-138d3ef5d965", "disabledPlans": [] } ] },
            { "id": "u3", "displayName": "Cia Unlicensed", "userPrincipalName": "cia@contoso.com", "accountEnabled": true, "assignedLicenses": [] }
        ] }
        """;

    private const string Registrations = """
        { "value": [
            { "id": "u1", "userPrincipalName": "anna@contoso.com", "isMfaRegistered": true, "methodsRegistered": ["microsoftAuthenticatorPush"] },
            { "id": "u3", "userPrincipalName": "cia@contoso.com", "isMfaRegistered": false, "methodsRegistered": [] }
        ] }
        """;

    private const string RoleDefinitions = """
        { "value": [ { "id": "62e90394-69f5-4237-9190-012177145e10", "displayName": "Global Administrator", "templateId": "62e90394-69f5-4237-9190-012177145e10" } ] }
        """;

    private const string RoleAssignments = """
        { "value": [
            { "id": "a1", "principalId": "u1", "roleDefinitionId": "62e90394-69f5-4237-9190-012177145e10", "directoryScopeId": "/",
              "principal": { "@odata.type": "#microsoft.graph.user", "id": "u1", "displayName": "Anna Admin", "userPrincipalName": "anna@contoso.com" } }
        ] }
        """;

    private const string Eligible = """
        { "value": [
            { "id": "e1", "principalId": "g1", "roleDefinitionId": "62e90394-69f5-4237-9190-012177145e10",
              "principal": { "@odata.type": "#microsoft.graph.group", "id": "g1", "displayName": "Break-glass group" } }
        ] }
        """;

    private const string Risks = """
        { "value": [
            { "id": "r1", "userId": "u1", "userDisplayName": "Anna Admin", "userPrincipalName": "anna@contoso.com", "activity": "signin",
              "riskLevel": "high", "riskState": "atRisk", "riskEventType": "anonymizedIPAddress", "ipAddress": "185.220.101.7",
              "detectedDateTime": "2026-12-16T22:00:00Z", "location": { "city": "Amsterdam", "countryOrRegion": "NL" } },
            { "id": "r2", "userId": "u1", "userDisplayName": "Anna Admin", "userPrincipalName": "anna@contoso.com", "activity": "user",
              "riskLevel": "medium", "riskState": "atRisk", "riskEventType": "leakedCredentials", "detectedDateTime": "2026-12-15T00:00:00Z" }
        ] }
        """;

    private const string Skus = """
        { "value": [
            { "skuId": "05e9a617-0261-4cee-bb44-138d3ef5d965", "skuPartNumber": "SPE_E3", "consumedUnits": 2, "prepaidUnits": { "enabled": 5, "suspended": 0, "warning": 0 } }
        ] }
        """;

    private static FakeGraphHandler FullTenant() => new FakeGraphHandler()
        .On("/v1.0/users", Users)
        .On("/v1.0/reports/authenticationMethods/userRegistrationDetails", Registrations)
        .On("/v1.0/roleManagement/directory/roleDefinitions", RoleDefinitions)
        .On("/v1.0/roleManagement/directory/roleAssignments", RoleAssignments)
        .On("/v1.0/roleManagement/directory/roleEligibilitySchedules", Eligible)
        .On("/v1.0/identityProtection/riskDetections", Risks)
        .On("/v1.0/subscribedSkus", Skus);

    [Fact]
    public async Task Security_data_maps_mfa_roles_passwords_and_risky_sign_ins()
    {
        var source = new GraphReportSource(FakeGraph.Client(FullTenant()));

        var data = await source.GetSecurityDataAsync();

        Assert.Empty(data.Unavailable);
        var accounts = data.Accounts.ToDictionary(a => a.User.Id);
        Assert.True(accounts["u1"].HasMfa);
        Assert.False(accounts["u3"].HasMfa);
        Assert.False(accounts["u2"].HasMfa); // Not in the registration report: no MFA registered.
        Assert.True(accounts["u2"].PasswordNeverExpires);
        Assert.Equal(new DateTimeOffset(2026, 12, 17, 8, 0, 0, TimeSpan.Zero), accounts["u1"].LastSignIn);

        Assert.Collection(
            data.RoleAssignments,
            a => Assert.Equal(("Anna Admin", "anna@contoso.com", "User", "Global Administrator", RoleAssignmentType.Active), (a.PrincipalName, a.PrincipalUpn, a.PrincipalType, a.RoleName, a.Type)),
            a => Assert.Equal(("Break-glass group", "Group", RoleAssignmentType.Eligible), (a.PrincipalName, a.PrincipalType, a.Type)));

        var risky = Assert.Single(data.RiskySignIns); // The user-level detection is not a sign-in.
        Assert.Equal(RiskLevel.High, risky.Level);
        Assert.Equal("Amsterdam, NL", risky.Location);
    }

    [Fact]
    public async Task Missing_roles_or_licenses_mark_sections_unavailable_instead_of_failing()
    {
        var handler = FullTenant()
            .Forbidden(SignInSelect)
            .Forbidden("/v1.0/reports/authenticationMethods/userRegistrationDetails")
            .Forbidden("/v1.0/roleManagement/directory/roleEligibilitySchedules")
            .Forbidden("/v1.0/identityProtection/riskDetections");
        var source = new GraphReportSource(FakeGraph.Client(handler));

        var data = await source.GetSecurityDataAsync();

        Assert.Equal(
            [SecuritySection.Mfa, SecuritySection.Inactive, SecuritySection.RiskySignIns],
            data.Unavailable.Select(u => u.Section).Order());
        Assert.All(data.Accounts, a => Assert.Null(a.HasMfa));
        Assert.Contains(handler.Requests, r => r.RequestUri!.AbsolutePath == "/v1.0/users" && !Uri.UnescapeDataString(r.RequestUri.Query).Contains("signInActivity"));
        Assert.Single(data.RoleAssignments); // Active roles still read without PIM.
        Assert.Empty(data.RiskySignIns);
    }

    [Fact]
    public async Task License_data_reads_seats_and_holders()
    {
        var source = new GraphReportSource(FakeGraph.Client(FullTenant()));

        var data = await source.GetLicenseDataAsync();

        var sku = Assert.Single(data.Licenses);
        Assert.Equal(("SPE_E3", "Microsoft 365 E3", 5, 2), (sku.SkuPartNumber, sku.Name, sku.PurchasedUnits, sku.ConsumedUnits));
        Assert.Equal(["u1", "u2"], data.Users.Select(u => u.User.Id));
        Assert.True(data.SignInsAvailable);

        var report = LicenseOptimizer.Analyze(data, new LicensePriceList(), 90, new DateTimeOffset(2026, 12, 18, 0, 0, 0, TimeSpan.Zero));
        Assert.Equal(3 + 1, report.Usage.Single().Wasted); // 3 unassigned + Bo (disabled).
        Assert.Equal(4 * 39m, report.TotalMonthlyWaste);
    }

    [Fact]
    public async Task License_data_without_sign_in_rights_says_so()
    {
        var source = new GraphReportSource(FakeGraph.Client(FullTenant().Forbidden(SignInSelect)));

        var data = await source.GetLicenseDataAsync();

        Assert.False(data.SignInsAvailable);
        Assert.Equal(2, data.Users.Count);
    }
}
