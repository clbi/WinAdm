using System.Net;
using System.Text.Json;
using WinAdm.Core.Abstractions;
using WinAdm.Core.Model;

namespace WinAdm.Graph.Tests;

public class GraphDirectoryWriterTests
{
    private const string CloudUser = """
        { "id": "c1", "displayName": "Cloud Carl", "userPrincipalName": "carl@contoso.com", "onPremisesSyncEnabled": null }
        """;

    private const string SyncedUser = """
        { "id": "s1", "displayName": "Synced Sara", "userPrincipalName": "sara@contoso.com", "onPremisesSyncEnabled": true,
          "onPremisesSecurityIdentifier": "S-1-5-21-1-2-3-1105", "onPremisesDistinguishedName": "CN=Synced Sara,OU=Users,DC=corp,DC=contoso,DC=com" }
        """;

    private const string SyncedManager = """
        { "id": "m1", "displayName": "Maria Manager", "userPrincipalName": "maria@contoso.com", "onPremisesSyncEnabled": true,
          "onPremisesSecurityIdentifier": "S-1-5-21-1-2-3-1200" }
        """;

    private const string CloudGroup = """{ "id": "g1", "displayName": "Sales Team", "groupTypes": ["Unified"] }""";

    private const string SyncedGroup = """
        { "id": "g2", "displayName": "SG-VPN", "groupTypes": [], "onPremisesSyncEnabled": true, "onPremisesSecurityIdentifier": "S-1-5-21-1-2-3-3001" }
        """;

    private const string DynamicGroup = """{ "id": "g3", "displayName": "All Sales", "groupTypes": ["DynamicMembership"] }""";

    private static (GraphDirectoryWriter Writer, FakeGraphHandler Graph, RecordingActiveDirectory Ad) Create(bool withAd = true)
    {
        var handler = new FakeGraphHandler()
            .On("GET", "/v1.0/users/c1", CloudUser)
            .On("GET", "/v1.0/users/s1", SyncedUser)
            .On("GET", "/v1.0/users/m1", SyncedManager)
            .On("GET", "/v1.0/groups/g1", CloudGroup)
            .On("GET", "/v1.0/groups/g2", SyncedGroup)
            .On("GET", "/v1.0/groups/g3", DynamicGroup);
        var ad = new RecordingActiveDirectory();
        return (new GraphDirectoryWriter(FakeGraph.Client(handler), withAd ? ad : null), handler, ad);
    }

    private static JsonElement Body(FakeGraphHandler graph, string call)
    {
        var body = graph.Calls.Last(c => c.Call == call).Body;
        Assert.NotNull(body);
        return JsonDocument.Parse(body!).RootElement;
    }

    private static NewUser NewCloudUser(string? manager = null) => new(
        "Nora New", "Nora", "New", "nora.new@contoso.com", null, "Sales", "Seller", "Stockholm", manager, "+46 70 1", "Start!Passw0rd", true,
        DirectorySource.EntraId, null, "nora.new@contoso.com", "SE");

    [Fact]
    public async Task Creates_a_cloud_user_through_graph_with_password_profile_and_manager()
    {
        var (writer, graph, ad) = Create();
        graph.On("POST", "/v1.0/users", """{ "id": "new1", "userPrincipalName": "nora.new@contoso.com" }""", HttpStatusCode.Created)
            .NoContent("PUT", "/v1.0/users/new1/manager/$ref");

        var id = await writer.CreateUserAsync(NewCloudUser(manager: "m1"));

        Assert.Equal("new1", id);
        var body = Body(graph, "POST /v1.0/users");
        Assert.True(body.GetProperty("accountEnabled").GetBoolean());
        Assert.Equal("nora.new", body.GetProperty("mailNickname").GetString());
        Assert.Equal("SE", body.GetProperty("usageLocation").GetString());
        Assert.Equal("Start!Passw0rd", body.GetProperty("passwordProfile").GetProperty("password").GetString());
        Assert.True(body.GetProperty("passwordProfile").GetProperty("forceChangePasswordNextSignIn").GetBoolean());
        Assert.EndsWith("/users/m1", Body(graph, "PUT /v1.0/users/new1/manager/$ref").GetProperty("@odata.id").GetString());
        Assert.Empty(ad.Calls);
    }

    [Fact]
    public async Task Creates_a_hybrid_user_in_ad_and_returns_a_pending_id()
    {
        var (writer, graph, ad) = Create();
        var user = NewCloudUser(manager: "m1") with { Source = DirectorySource.Hybrid, SamAccountName = "nnew", OrganizationalUnit = "OU=Users,DC=corp,DC=contoso,DC=com" };

        var id = await writer.CreateUserAsync(user);

        Assert.Equal("ad:S-1-5-21-1-2-3-9999", id);
        Assert.Equal(["CreateUser nora.new@contoso.com manager=S-1-5-21-1-2-3-1200"], ad.Calls);
        Assert.DoesNotContain(graph.Calls, c => c.Call.StartsWith("POST", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Hybrid_user_with_cloud_only_manager_is_refused_before_anything_is_created()
    {
        var (writer, _, ad) = Create();
        var user = NewCloudUser(manager: "c1") with { Source = DirectorySource.Hybrid, SamAccountName = "nnew", OrganizationalUnit = "OU=Users,DC=x" };

        var ex = await Assert.ThrowsAsync<DirectoryWriteException>(() => writer.CreateUserAsync(user));

        Assert.Contains("cloud-only", ex.Message);
        Assert.Empty(ad.Calls);
    }

    [Fact]
    public async Task Cloud_user_writes_go_to_graph()
    {
        var (writer, graph, ad) = Create();
        graph.NoContent("PATCH", "/v1.0/users/c1").NoContent("POST", "/v1.0/users/c1/revokeSignInSessions");

        await writer.SetEnabledAsync("c1", false);
        Assert.False(Body(graph, "PATCH /v1.0/users/c1").GetProperty("accountEnabled").GetBoolean());

        await writer.ResetPasswordAsync("c1", "N3w!Password", mustChangeAtNextSignIn: false);
        var profile = Body(graph, "PATCH /v1.0/users/c1").GetProperty("passwordProfile");
        Assert.Equal("N3w!Password", profile.GetProperty("password").GetString());
        Assert.False(profile.GetProperty("forceChangePasswordNextSignIn").GetBoolean());

        await writer.RevokeSessionsAsync("c1");
        Assert.Contains(graph.Calls, c => c.Call == "POST /v1.0/users/c1/revokeSignInSessions");
        Assert.Empty(ad.Calls);
    }

    [Fact]
    public async Task Update_sends_only_given_fields_and_clears_empty_ones()
    {
        var (writer, graph, _) = Create();
        graph.NoContent("PATCH", "/v1.0/users/c1").NoContent("DELETE", "/v1.0/users/c1/manager/$ref");

        await writer.UpdateUserAsync("c1", new UserUpdate(JobTitle: "Lead", Office: "", Manager: ""));

        var body = Body(graph, "PATCH /v1.0/users/c1");
        Assert.Equal("Lead", body.GetProperty("jobTitle").GetString());
        Assert.Equal(JsonValueKind.Null, body.GetProperty("officeLocation").ValueKind);
        Assert.False(body.TryGetProperty("department", out _));
        Assert.Contains(graph.Calls, c => c.Call == "DELETE /v1.0/users/c1/manager/$ref");
    }

    [Fact]
    public async Task Synced_user_writes_go_to_ad_by_sid()
    {
        var (writer, graph, ad) = Create();

        await writer.SetEnabledAsync("s1", false);
        await writer.ResetPasswordAsync("s1", "N3w!Password", true);
        await writer.UnlockAsync("s1");
        await writer.UpdateUserAsync("s1", new UserUpdate(Department: "IT", Manager: "m1"));
        await writer.MoveToOrganizationalUnitAsync("s1", "OU=Leavers,DC=corp,DC=contoso,DC=com");

        Assert.Equal(
        [
            "SetEnabled S-1-5-21-1-2-3-1105 False",
            "ResetPassword S-1-5-21-1-2-3-1105 must=True",
            "Unlock S-1-5-21-1-2-3-1105",
            "Update S-1-5-21-1-2-3-1105 manager=S-1-5-21-1-2-3-1200",
            "Move S-1-5-21-1-2-3-1105 OU=Leavers,DC=corp,DC=contoso,DC=com",
        ], ad.Calls);
        Assert.DoesNotContain(graph.Calls, c => !c.Call.StartsWith("GET", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Revoking_sessions_of_a_synced_user_still_uses_graph()
    {
        var (writer, graph, ad) = Create();
        graph.NoContent("POST", "/v1.0/users/s1/revokeSignInSessions");

        await writer.RevokeSessionsAsync("s1");

        Assert.Contains(graph.Calls, c => c.Call == "POST /v1.0/users/s1/revokeSignInSessions");
        Assert.Empty(ad.Calls);
    }

    [Fact]
    public async Task Synced_user_without_ad_connection_is_refused_with_an_explanation()
    {
        var (writer, _, _) = Create(withAd: false);

        var ex = await Assert.ThrowsAsync<DirectoryWriteException>(() => writer.SetEnabledAsync("s1", false));

        Assert.Contains("synced from on-premises AD", ex.Message);
    }

    [Fact]
    public async Task Cloud_only_users_cannot_be_unlocked_or_moved()
    {
        var (writer, _, _) = Create();

        await Assert.ThrowsAsync<DirectoryWriteException>(() => writer.UnlockAsync("c1"));
        await Assert.ThrowsAsync<DirectoryWriteException>(() => writer.MoveToOrganizationalUnitAsync("c1", "OU=X,DC=y"));
    }

    [Fact]
    public async Task Cloud_group_membership_uses_graph_and_ignores_existing_members()
    {
        var (writer, graph, ad) = Create();
        graph.Error("POST", "/v1.0/groups/g1/members/$ref", HttpStatusCode.BadRequest, "Request_BadRequest",
                "One or more added object references already exist for the following modified properties: 'members'.")
            .NotFound("/v1.0/groups/g1/members/s1/$ref");

        await writer.AddGroupMemberAsync("g1", "s1");
        await writer.RemoveGroupMemberAsync("g1", "s1");

        Assert.EndsWith("/directoryObjects/s1", Body(graph, "POST /v1.0/groups/g1/members/$ref").GetProperty("@odata.id").GetString());
        Assert.Contains(graph.Calls, c => c.Call == "DELETE /v1.0/groups/g1/members/s1/$ref");
        Assert.Empty(ad.Calls);
    }

    [Fact]
    public async Task Synced_group_membership_uses_ad()
    {
        var (writer, _, ad) = Create();

        await writer.AddGroupMemberAsync("g2", "s1");
        await writer.RemoveGroupMemberAsync("g2", "s1");

        Assert.Equal(["AddMember S-1-5-21-1-2-3-3001 S-1-5-21-1-2-3-1105", "RemoveMember S-1-5-21-1-2-3-3001 S-1-5-21-1-2-3-1105"], ad.Calls);
    }

    [Fact]
    public async Task Cloud_user_cannot_join_an_ad_group_and_dynamic_groups_are_refused()
    {
        var (writer, _, _) = Create();

        var adGroup = await Assert.ThrowsAsync<DirectoryWriteException>(() => writer.AddGroupMemberAsync("g2", "c1"));
        var dynamic = await Assert.ThrowsAsync<DirectoryWriteException>(() => writer.AddGroupMemberAsync("g3", "c1"));

        Assert.Contains("cloud-only", adGroup.Message);
        Assert.Contains("dynamic membership", dynamic.Message);
    }

    [Fact]
    public async Task Licenses_are_assigned_and_removed_with_assignLicense()
    {
        var (writer, graph, _) = Create();
        const string sku = "f30db892-07e9-47e9-837c-80727f46fd3d";
        graph.On("POST", "/v1.0/users/s1/assignLicense", SyncedUser);

        await writer.AssignLicenseAsync("s1", sku);
        var add = Body(graph, "POST /v1.0/users/s1/assignLicense");
        Assert.Equal(sku, add.GetProperty("addLicenses")[0].GetProperty("skuId").GetString());
        Assert.Equal(0, add.GetProperty("removeLicenses").GetArrayLength());

        await writer.RemoveLicenseAsync("s1", sku);
        var remove = Body(graph, "POST /v1.0/users/s1/assignLicense");
        Assert.Equal(sku, remove.GetProperty("removeLicenses")[0].GetString());
    }

    [Fact]
    public async Task Pending_ad_user_gets_ad_changes_but_a_clear_message_for_cloud_ones()
    {
        var (writer, graph, ad) = Create();
        graph.On("GET", "/v1.0/users", """{ "value": [] }""");

        await writer.AddGroupMemberAsync("g2", "ad:S-1-5-21-1-2-3-9999");
        var ex = await Assert.ThrowsAsync<DirectoryWriteException>(() => writer.AssignLicenseAsync("ad:S-1-5-21-1-2-3-9999", "f30db892-07e9-47e9-837c-80727f46fd3d"));

        Assert.Equal(["AddMember S-1-5-21-1-2-3-3001 S-1-5-21-1-2-3-9999"], ad.Calls);
        Assert.Contains("not synced it to Entra ID yet", ex.Message);
        var lookup = graph.Requests.Last(r => r.RequestUri!.AbsolutePath == "/v1.0/users");
        Assert.Contains("onPremisesSecurityIdentifier eq 'S-1-5-21-1-2-3-9999'", Uri.UnescapeDataString(lookup.RequestUri!.Query));
    }

    [Fact]
    public async Task Pending_ad_user_that_has_synced_is_licensed_through_graph()
    {
        var (writer, graph, _) = Create();
        graph.On("GET", "/v1.0/users", $$"""{ "value": [ {{SyncedUser}} ] }""")
            .On("POST", "/v1.0/users/s1/assignLicense", SyncedUser);

        await writer.AssignLicenseAsync("ad:S-1-5-21-1-2-3-1105", "f30db892-07e9-47e9-837c-80727f46fd3d");

        Assert.Contains(graph.Calls, c => c.Call == "POST /v1.0/users/s1/assignLicense");
    }

    [Fact]
    public async Task Forbidden_is_explained()
    {
        var (writer, graph, _) = Create();
        graph.Forbidden("/v1.0/users/c1/revokeSignInSessions");

        var ex = await Assert.ThrowsAsync<DirectoryWriteException>(() => writer.RevokeSessionsAsync("c1"));

        Assert.Contains("You do not have permission to sign the user out for carl@contoso.com", ex.Message);
        Assert.Contains("Insufficient privileges", ex.Message);
    }

    [Fact]
    public async Task Mailbox_settings_put_aliases_in_ad_and_refuse_what_needs_exchange()
    {
        var (writer, _, ad) = Create();

        await writer.ConfigureMailboxAsync("c1", new MailboxSettings([], null, null, false));
        await writer.ConfigureMailboxAsync("s1", new MailboxSettings(["sara.s@contoso.com"], null, null, false));
        var cloudAlias = await Assert.ThrowsAsync<DirectoryWriteException>(() =>
            writer.ConfigureMailboxAsync("c1", new MailboxSettings(["carl.c@contoso.com"], null, null, false)));
        var timeZone = await Assert.ThrowsAsync<DirectoryWriteException>(() =>
            writer.ConfigureMailboxAsync("s1", new MailboxSettings([], null, "W. Europe Standard Time", false)));
        await Assert.ThrowsAsync<DirectoryWriteException>(() => writer.SetMailboxTypeAsync("s1", MailboxType.SharedMailbox));

        Assert.Equal(["ProxyAddresses S-1-5-21-1-2-3-1105 sara.s@contoso.com"], ad.Calls);
        Assert.Contains("Exchange", cloudAlias.Message);
        Assert.Contains("Exchange", timeZone.Message);
    }

    [Theory]
    [InlineData("nora.new@contoso.com", "nora.new")]
    [InlineData("åsa öberg@contoso.com", "saberg")]
    [InlineData("@contoso.com", "user")]
    public void Mail_nickname_keeps_allowed_characters(string upn, string expected) =>
        Assert.Equal(expected, GraphDirectoryWriter.MailNickname(upn));

    private sealed class RecordingActiveDirectory : IOnPremisesDirectory
    {
        public List<string> Calls { get; } = [];

        public Task<OnPremisesObject> CreateUserAsync(NewUser user, OnPremisesObject? manager, CancellationToken cancellationToken = default)
        {
            Calls.Add($"CreateUser {user.UserPrincipalName} manager={manager?.SecurityIdentifier}");
            return Task.FromResult(new OnPremisesObject("S-1-5-21-1-2-3-9999", $"CN={user.DisplayName},{user.OrganizationalUnit}"));
        }

        public Task UpdateUserAsync(OnPremisesObject user, UserUpdate update, OnPremisesObject? manager, CancellationToken cancellationToken = default) =>
            Record($"Update {user.SecurityIdentifier} manager={manager?.SecurityIdentifier}");

        public Task SetEnabledAsync(OnPremisesObject user, bool enabled, CancellationToken cancellationToken = default) =>
            Record($"SetEnabled {user.SecurityIdentifier} {enabled}");

        public Task ResetPasswordAsync(OnPremisesObject user, string newPassword, bool mustChangeAtNextSignIn, CancellationToken cancellationToken = default) =>
            Record($"ResetPassword {user.SecurityIdentifier} must={mustChangeAtNextSignIn}");

        public Task UnlockAsync(OnPremisesObject user, CancellationToken cancellationToken = default) => Record($"Unlock {user.SecurityIdentifier}");

        public Task<bool?> IsLockedOutAsync(OnPremisesObject user, CancellationToken cancellationToken = default) => Task.FromResult<bool?>(true);

        public Task AddGroupMemberAsync(OnPremisesObject group, OnPremisesObject member, CancellationToken cancellationToken = default) =>
            Record($"AddMember {group.SecurityIdentifier} {member.SecurityIdentifier}");

        public Task RemoveGroupMemberAsync(OnPremisesObject group, OnPremisesObject member, CancellationToken cancellationToken = default) =>
            Record($"RemoveMember {group.SecurityIdentifier} {member.SecurityIdentifier}");

        public Task AddProxyAddressesAsync(OnPremisesObject user, IReadOnlyList<string> smtpAddresses, CancellationToken cancellationToken = default) =>
            Record($"ProxyAddresses {user.SecurityIdentifier} {string.Join(",", smtpAddresses)}");

        public Task MoveAsync(OnPremisesObject user, string organizationalUnitDn, CancellationToken cancellationToken = default) =>
            Record($"Move {user.SecurityIdentifier} {organizationalUnitDn}");

        private Task Record(string call)
        {
            Calls.Add(call);
            return Task.CompletedTask;
        }
    }
}
