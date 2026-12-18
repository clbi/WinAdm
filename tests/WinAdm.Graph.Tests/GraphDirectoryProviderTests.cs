using WinAdm.Core.Model;

namespace WinAdm.Graph.Tests;

public class GraphDirectoryProviderTests
{
    private const string Users = """
        {
          "value": [
            { "id": "u1", "displayName": "Anna Andersson", "userPrincipalName": "anna@contoso.com", "onPremisesSamAccountName": "anna",
              "mail": "anna@contoso.com", "department": "Finance", "jobTitle": "Controller", "accountEnabled": true, "onPremisesSyncEnabled": true },
            { "id": "u2", "displayName": "Bo Berg", "userPrincipalName": "bo@contoso.com", "accountEnabled": false }
          ],
          "@odata.nextLink": "https://graph.microsoft.com/v1.0/users/page2"
        }
        """;

    private const string UsersPage2 = """
        { "value": [ { "id": "u3", "displayName": "Cecilia Carlsson", "userPrincipalName": "cecilia@contoso.com", "accountEnabled": true } ] }
        """;

    private const string Groups = """
        {
          "value": [
            { "id": "g1", "displayName": "Finance", "groupTypes": ["Unified"], "securityEnabled": false, "mailEnabled": true, "mail": "finance@contoso.com" },
            { "id": "g2", "displayName": "SG-VPN", "groupTypes": [], "securityEnabled": true, "mailEnabled": false, "onPremisesSyncEnabled": true },
            { "id": "g3", "displayName": "All staff", "groupTypes": [], "securityEnabled": false, "mailEnabled": true }
          ]
        }
        """;

    private const string Devices = """
        { "value": [ { "id": "d1", "displayName": "LAPTOP-01", "operatingSystem": "Windows", "isCompliant": true,
                       "approximateLastSignInDateTime": "2026-12-01T08:00:00Z", "onPremisesSyncEnabled": true } ] }
        """;

    private const string Anna = """
        { "id": "u1", "displayName": "Anna Andersson", "userPrincipalName": "anna@contoso.com", "onPremisesSamAccountName": "anna",
          "accountEnabled": true, "onPremisesSyncEnabled": true, "officeLocation": "Stockholm", "mobilePhone": "+46 70 000 00 00",
          "lastPasswordChangeDateTime": "2026-11-01T10:00:00Z",
          "onPremisesDistinguishedName": "CN=Anna Andersson,OU=Users,DC=contoso,DC=local",
          "onPremisesProvisioningErrors": [], "onPremisesSecurityIdentifier": "S-1-5-21-1-2-3-1105",
          "manager": { "@odata.type": "#microsoft.graph.user", "id": "m1", "displayName": "Maria Manager" } }
        """;

    private const string AnnaMemberOf = """
        { "value": [
            { "@odata.type": "#microsoft.graph.group", "id": "g2", "displayName": "SG-VPN", "groupTypes": [], "securityEnabled": true, "onPremisesSyncEnabled": true },
            { "@odata.type": "#microsoft.graph.directoryRole", "id": "r1", "displayName": "Helpdesk Administrator" },
            { "@odata.type": "#microsoft.graph.group", "id": "g1", "displayName": "Finance", "groupTypes": ["Unified"] }
        ] }
        """;

    private const string AnnaLicenses = """
        { "value": [ { "id": "l1", "skuId": "f30db892-07e9-47e9-837c-80727f46fd3d", "skuPartNumber": "SPB" } ] }
        """;

    private const string AnnaMethods = """
        { "value": [
            { "@odata.type": "#microsoft.graph.passwordAuthenticationMethod", "id": "p" },
            { "@odata.type": "#microsoft.graph.microsoftAuthenticatorAuthenticationMethod", "id": "a", "displayName": "iPhone 15" },
            { "@odata.type": "#microsoft.graph.phoneAuthenticationMethod", "id": "ph", "phoneNumber": "+46 70XXXXX00", "phoneType": "mobile" },
            { "@odata.type": "#microsoft.graph.fido2AuthenticationMethod", "id": "f", "displayName": "YubiKey 5" }
        ] }
        """;

    private const string AnnaDevices = """
        { "value": [
            { "@odata.type": "#microsoft.graph.device", "id": "d1", "displayName": "LAPTOP-01", "operatingSystem": "Windows", "isCompliant": true }
        ] }
        """;

    private const string AnnaSignIn = """
        { "id": "u1", "signInActivity": { "lastSignInDateTime": "2026-12-16T07:00:00Z", "lastSuccessfulSignInDateTime": "2026-12-16T07:30:00Z" } }
        """;

    private static FakeGraphHandler AnnaRoutes() => new FakeGraphHandler()
        .On("/v1.0/users/u1", Anna)
        .On("/v1.0/users/u1?select=id,signInActivity", AnnaSignIn)
        .On("/v1.0/users/u1/memberOf", AnnaMemberOf)
        .On("/v1.0/users/u1/licenseDetails", AnnaLicenses)
        .On("/v1.0/users/u1/authentication/methods", AnnaMethods)
        .On("/v1.0/users/u1/registeredDevices", AnnaDevices);

    [Fact]
    public async Task Load_all_maps_users_groups_and_devices_and_follows_paging()
    {
        var handler = new FakeGraphHandler()
            .On("/v1.0/users", Users)
            .On("/v1.0/users/page2", UsersPage2)
            .On("/v1.0/groups", Groups)
            .On("/v1.0/devices", Devices);
        var provider = new GraphDirectoryProvider(FakeGraph.Client(handler));

        var all = await provider.LoadAllAsync();

        var users = all.OfType<UserSummary>().ToList();
        Assert.Equal(["Anna Andersson", "Bo Berg", "Cecilia Carlsson"], users.Select(u => u.DisplayName));
        var anna = users[0];
        Assert.Equal(DirectorySource.Hybrid, anna.Source);
        Assert.Equal("anna", anna.SamAccountName);
        Assert.Equal("Finance", anna.Department);
        Assert.False(users[1].Enabled);
        Assert.Equal(DirectorySource.EntraId, users[1].Source);

        var groups = all.OfType<GroupSummary>().ToDictionary(g => g.DisplayName);
        Assert.Equal(GroupType.Microsoft365, groups["Finance"].Type);
        Assert.Equal(GroupType.Security, groups["SG-VPN"].Type);
        Assert.Equal(DirectorySource.Hybrid, groups["SG-VPN"].Source);
        Assert.Equal(GroupType.Distribution, groups["All staff"].Type);
        Assert.Null(groups["Finance"].MemberCount);

        var device = Assert.Single(all.OfType<DeviceSummary>());
        Assert.Equal("LAPTOP-01", device.DisplayName);
        Assert.True(device.Compliant);
        Assert.Equal(DirectorySource.Hybrid, device.Source);
        Assert.Equal(new DateTimeOffset(2026, 12, 1, 8, 0, 0, TimeSpan.Zero), device.LastSeen);
    }

    [Fact]
    public async Task Requests_carry_the_bearer_token_and_ask_only_for_needed_fields()
    {
        var handler = new FakeGraphHandler()
            .On("/v1.0/users", UsersPage2)
            .On("/v1.0/groups", """{ "value": [] }""")
            .On("/v1.0/devices", """{ "value": [] }""");
        var tokens = new FakeTokenSource();
        var provider = new GraphDirectoryProvider(FakeGraph.Client(handler, tokens));

        await provider.LoadAllAsync();

        Assert.All(handler.Requests, r =>
        {
            Assert.Equal("Bearer", r.Headers.Authorization?.Scheme);
            Assert.Equal(FakeTokenSource.Token, r.Headers.Authorization?.Parameter);
        });
        Assert.All(tokens.RequestedScopes, s => Assert.Equal([GraphScopes.Default], s));
        var usersQuery = Uri.UnescapeDataString(handler.Requests.Single(r => r.RequestUri!.AbsolutePath == "/v1.0/users").RequestUri!.Query);
        Assert.Contains("$select=id,displayName,userPrincipalName", usersQuery);
        Assert.Contains("$top=999", usersQuery);
    }

    [Fact]
    public async Task User_details_merge_profile_groups_licenses_mfa_devices_and_sign_in()
    {
        var provider = new GraphDirectoryProvider(FakeGraph.Client(AnnaRoutes()));

        var details = await provider.GetUserDetailsAsync("u1");

        Assert.NotNull(details);
        Assert.Equal("Anna Andersson", details.Summary.DisplayName);
        Assert.Equal("Maria Manager", details.Manager);
        Assert.Equal("Stockholm", details.Office);
        Assert.Equal("CN=Anna Andersson,OU=Users,DC=contoso,DC=local", details.DistinguishedName);
        Assert.Equal(SyncStatus.InSync, details.SyncStatus);
        Assert.Equal(new DateTimeOffset(2026, 11, 1, 10, 0, 0, TimeSpan.Zero), details.PasswordLastSet);
        Assert.Equal(new DateTimeOffset(2026, 12, 16, 7, 30, 0, TimeSpan.Zero), details.LastSignIn);

        // Directory roles in memberOf are not groups.
        Assert.Equal(["Finance", "SG-VPN"], details.Groups.Select(g => g.DisplayName));
        Assert.Equal("SPB", Assert.Single(details.Licenses).Name);

        // The password is not an MFA method.
        Assert.Equal(["Microsoft Authenticator", "Phone", "FIDO2 security key"], details.MfaMethods.Select(m => m.Type));
        Assert.Equal("iPhone 15", details.MfaMethods[0].Detail);
        Assert.Equal("Mobile +46 70XXXXX00", details.MfaMethods[1].Detail);

        Assert.Equal("LAPTOP-01", Assert.Single(details.Devices).DisplayName);
        Assert.Null(details.Mailbox);
    }

    [Fact]
    public async Task Fields_the_technician_may_not_read_are_left_empty()
    {
        var handler = AnnaRoutes()
            .Forbidden("/v1.0/users/u1?select=id,signInActivity")
            .Forbidden("/v1.0/users/u1/authentication/methods")
            .Forbidden("/v1.0/users/u1/licenseDetails");
        var provider = new GraphDirectoryProvider(FakeGraph.Client(handler));

        var details = await provider.GetUserDetailsAsync("u1");

        Assert.NotNull(details);
        Assert.Null(details.LastSignIn);
        Assert.Empty(details.MfaMethods);
        Assert.Empty(details.Licenses);
        Assert.Equal(2, details.Groups.Count);
    }

    [Fact]
    public async Task Unknown_user_returns_null()
    {
        var provider = new GraphDirectoryProvider(FakeGraph.Client(new FakeGraphHandler().NotFound("/v1.0/users/nope")));

        Assert.Null(await provider.GetUserDetailsAsync("nope"));
    }

    [Fact]
    public async Task Cloud_only_user_with_provisioning_errors_is_reported()
    {
        var withErrors = """
            { "id": "u1", "displayName": "Anna", "userPrincipalName": "anna@contoso.com", "onPremisesSyncEnabled": true,
              "onPremisesProvisioningErrors": [ { "category": "PropertyConflict", "propertyCausingError": "ProxyAddresses", "value": "smtp:anna@contoso.com" } ] }
            """;
        var handler = AnnaRoutes().On("/v1.0/users/u1", withErrors);

        var details = await new GraphDirectoryProvider(FakeGraph.Client(handler)).GetUserDetailsAsync("u1");

        Assert.Equal(SyncStatus.SyncError, details!.SyncStatus);
        Assert.Null(details.Manager);
    }

    [Fact]
    public async Task Server_errors_other_than_access_denied_are_not_swallowed()
    {
        var handler = AnnaRoutes().On(
            "/v1.0/users/u1/memberOf",
            """{"error":{"code":"BadRequest","message":"Broken"}}""",
            System.Net.HttpStatusCode.BadRequest);

        await Assert.ThrowsAnyAsync<Exception>(() => new GraphDirectoryProvider(FakeGraph.Client(handler)).GetUserDetailsAsync("u1"));
    }

    [Fact]
    public async Task Lockout_of_a_synced_user_is_read_from_ad()
    {
        var ad = new LockoutOnly(lockedOut: true);
        var provider = new GraphDirectoryProvider(FakeGraph.Client(AnnaRoutes()), ad);

        var details = await provider.GetUserDetailsAsync("u1");

        Assert.True(details!.LockedOut);
        Assert.Equal("S-1-5-21-1-2-3-1105", ad.Asked?.SecurityIdentifier);
    }

    [Fact]
    public async Task Unknown_ad_lockout_shows_as_not_locked()
    {
        var provider = new GraphDirectoryProvider(FakeGraph.Client(AnnaRoutes()), new LockoutOnly(lockedOut: null));

        Assert.False((await provider.GetUserDetailsAsync("u1"))!.LockedOut);
    }

    private sealed class LockoutOnly(bool? lockedOut) : WinAdm.Core.Abstractions.IOnPremisesDirectory
    {
        public WinAdm.Core.Abstractions.OnPremisesObject? Asked { get; private set; }

        public Task<bool?> IsLockedOutAsync(WinAdm.Core.Abstractions.OnPremisesObject user, CancellationToken cancellationToken = default)
        {
            Asked = user;
            return Task.FromResult(lockedOut);
        }

        public Task<WinAdm.Core.Abstractions.OnPremisesObject> CreateUserAsync(WinAdm.Core.Abstractions.NewUser user, WinAdm.Core.Abstractions.OnPremisesObject? manager, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task UpdateUserAsync(WinAdm.Core.Abstractions.OnPremisesObject user, WinAdm.Core.Abstractions.UserUpdate update, WinAdm.Core.Abstractions.OnPremisesObject? manager, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task SetEnabledAsync(WinAdm.Core.Abstractions.OnPremisesObject user, bool enabled, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task ResetPasswordAsync(WinAdm.Core.Abstractions.OnPremisesObject user, string newPassword, bool mustChangeAtNextSignIn, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task UnlockAsync(WinAdm.Core.Abstractions.OnPremisesObject user, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task AddGroupMemberAsync(WinAdm.Core.Abstractions.OnPremisesObject group, WinAdm.Core.Abstractions.OnPremisesObject member, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task RemoveGroupMemberAsync(WinAdm.Core.Abstractions.OnPremisesObject group, WinAdm.Core.Abstractions.OnPremisesObject member, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task AddProxyAddressesAsync(WinAdm.Core.Abstractions.OnPremisesObject user, IReadOnlyList<string> smtpAddresses, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task MoveAsync(WinAdm.Core.Abstractions.OnPremisesObject user, string organizationalUnitDn, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }
}
