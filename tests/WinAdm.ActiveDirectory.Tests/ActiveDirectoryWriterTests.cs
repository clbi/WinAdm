using System.Text;
using WinAdm.Core.Abstractions;
using WinAdm.Core.Model;

namespace WinAdm.ActiveDirectory.Tests;

public class ActiveDirectoryWriterTests
{
    private const string Ou = "OU=Users,OU=Contoso,DC=corp,DC=contoso,DC=com";
    private const string Leavers = "OU=Leavers,DC=corp,DC=contoso,DC=com";
    private const string AnnaDn = "CN=Anna Andersson," + Ou;
    private const string AnnaSid = "S-1-5-21-1-2-3-1105";
    private const string BossDn = "CN=Maria Manager," + Ou;
    private const string BossSid = "S-1-5-21-1-2-3-1200";
    private const string VpnDn = "CN=SG-VPN,OU=Groups,DC=corp,DC=contoso,DC=com";
    private const string VpnSid = "S-1-5-21-1-2-3-3001";

    private static readonly OnPremisesObject Anna = new(AnnaSid, AnnaDn);
    private static readonly OnPremisesObject Vpn = new(VpnSid);

    private static (ActiveDirectoryWriter Writer, FakeLdapSession Ldap) Create()
    {
        var ldap = new FakeLdapSession();
        ldap.AddObject(Ou, "S-1-5-21-1-2-3-10");
        ldap.AddObject(Leavers, "S-1-5-21-1-2-3-11");
        ldap.AddObject(AnnaDn, AnnaSid, ("userAccountControl", "66048"), ("proxyAddresses", "SMTP:anna@contoso.com"), ("msDS-User-Account-Control-Computed", "16"));
        ldap.AddObject(BossDn, BossSid, ("userAccountControl", "512"));
        ldap.AddObject(VpnDn, VpnSid);
        return (new ActiveDirectoryWriter(() => ldap), ldap);
    }

    private static NewUser NewUser(bool mustChange = true) => new(
        "Nora New", "Nora", "New", "nora.new@contoso.com", "nnew", "Sales", "Seller", "Stockholm", null, "+46 70 1",
        "Start!Passw0rd", mustChange, DirectorySource.Hybrid, Ou, "nora.new@contoso.com");

    [Fact]
    public async Task Creates_a_user_disabled_then_sets_password_and_enables_it()
    {
        var (writer, ldap) = Create();

        var created = await writer.CreateUserAsync(NewUser(), new OnPremisesObject(BossSid));

        var dn = "CN=Nora New," + Ou;
        Assert.Equal(dn, created.DistinguishedName);
        Assert.StartsWith("S-1-5-21-1-2-3-", created.SecurityIdentifier);
        Assert.Equal("nnew", ldap.Value(dn, "sAMAccountName"));
        Assert.Equal("nora.new@contoso.com", ldap.Value(dn, "userPrincipalName"));
        Assert.Equal(BossDn, ldap.Value(dn, "manager"));
        Assert.Equal("SMTP:nora.new@contoso.com", ldap.Value(dn, "proxyAddresses"));
        Assert.Equal("Stockholm", ldap.Value(dn, "physicalDeliveryOfficeName"));
        Assert.Equal("512", ldap.Value(dn, "userAccountControl"));
        Assert.Equal("0", ldap.Value(dn, "pwdLastSet"));
        Assert.Equal("\"Start!Passw0rd\"", Encoding.Unicode.GetString((byte[])ldap.Values(dn, "unicodePwd")[0]));
        Assert.Equal(["Add", "Modify", "Modify"], ldap.Log.Where(l => l.Contains(dn, StringComparison.Ordinal) && !l.StartsWith("Get", StringComparison.Ordinal)).Select(l => l.Split(' ')[0]));
        Assert.Contains("Add " + dn, ldap.Log);
    }

    [Fact]
    public async Task Created_user_is_removed_again_when_the_password_is_refused()
    {
        var (writer, ldap) = Create();
        ldap.FailOn["Modify:unicodePwd"] = new LdapOperationException(LdapResultCode.ConstraintViolation, "0000052D: Constraint violation");

        var ex = await Assert.ThrowsAsync<DirectoryWriteException>(() => writer.CreateUserAsync(NewUser(), null));

        Assert.Contains("password policy", ex.Message);
        Assert.False(ldap.Exists("CN=Nora New," + Ou));
    }

    [Fact]
    public async Task Create_explains_name_clashes_and_missing_ous()
    {
        var (writer, _) = Create();

        var clash = await Assert.ThrowsAsync<DirectoryWriteException>(() =>
            writer.CreateUserAsync(NewUser() with { DisplayName = "Anna Andersson" }, null));
        var noOu = await Assert.ThrowsAsync<DirectoryWriteException>(() =>
            writer.CreateUserAsync(NewUser() with { OrganizationalUnit = "OU=Nope,DC=corp,DC=contoso,DC=com" }, null));

        Assert.Contains("already exists", clash.Message);
        Assert.Contains("does not exist", noOu.Message);
    }

    [Fact]
    public async Task Names_with_special_characters_are_escaped_in_the_dn()
    {
        var (writer, ldap) = Create();

        await writer.CreateUserAsync(NewUser() with { DisplayName = "Berg, Bo" }, null);

        Assert.True(ldap.Exists(@"CN=Berg\, Bo," + Ou));
    }

    [Fact]
    public async Task Passwords_need_an_encrypted_connection()
    {
        var (writer, ldap) = Create();
        ldap.IsEncrypted = false;

        var ex = await Assert.ThrowsAsync<DirectoryWriteException>(() => writer.ResetPasswordAsync(Anna, "N3w!Password", true));

        Assert.Contains("encrypted", ex.Message);
        Assert.DoesNotContain(ldap.Log, l => l.StartsWith("Modify", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Reset_password_sets_unicodePwd_and_pwdLastSet()
    {
        var (writer, ldap) = Create();

        await writer.ResetPasswordAsync(Anna, "N3w!Password", mustChangeAtNextSignIn: false);

        Assert.Equal("\"N3w!Password\"", Encoding.Unicode.GetString((byte[])ldap.Values(AnnaDn, "unicodePwd")[0]));
        Assert.Equal("-1", ldap.Value(AnnaDn, "pwdLastSet"));
    }

    [Fact]
    public async Task Disable_and_enable_flip_only_the_disable_bit()
    {
        var (writer, ldap) = Create();

        await writer.SetEnabledAsync(Anna, false);
        Assert.Equal("66050", ldap.Value(AnnaDn, "userAccountControl")); // 66048 = normal + password never expires

        await writer.SetEnabledAsync(Anna, true);
        Assert.Equal("66048", ldap.Value(AnnaDn, "userAccountControl"));
    }

    [Fact]
    public async Task Objects_are_found_by_sid_even_when_the_dn_is_stale()
    {
        var (writer, ldap) = Create();

        await writer.UnlockAsync(new OnPremisesObject(AnnaSid, "CN=Anna Andersson,OU=Old,DC=corp,DC=contoso,DC=com"));

        Assert.Equal("0", ldap.Value(AnnaDn, "lockoutTime"));
    }

    [Fact]
    public async Task Unknown_objects_are_reported()
    {
        var (writer, _) = Create();

        var ex = await Assert.ThrowsAsync<DirectoryWriteException>(() => writer.UnlockAsync(new OnPremisesObject("S-1-5-21-9-9-9-9")));

        Assert.Contains("not found in Active Directory", ex.Message);
    }

    [Fact]
    public async Task Update_sets_clears_and_leaves_attributes()
    {
        var (writer, ldap) = Create();

        await writer.UpdateUserAsync(Anna, new UserUpdate(Department: "IT", JobTitle: "", Manager: "graph-id-of-maria"), new OnPremisesObject(BossSid));

        Assert.Equal("IT", ldap.Value(AnnaDn, "department"));
        Assert.Empty(ldap.Values(AnnaDn, "title"));
        Assert.Equal(BossDn, ldap.Value(AnnaDn, "manager"));
        Assert.Contains(ldap.Log, l => l == $"Modify {AnnaDn} Replace:department;Replace:title;Replace:manager");
    }

    [Fact]
    public async Task Group_membership_is_idempotent()
    {
        var (writer, ldap) = Create();

        await writer.AddGroupMemberAsync(Vpn, Anna);
        await writer.AddGroupMemberAsync(Vpn, Anna);
        Assert.Equal([AnnaDn], ldap.Values(VpnDn, "member"));

        await writer.RemoveGroupMemberAsync(Vpn, Anna);
        await writer.RemoveGroupMemberAsync(Vpn, Anna);
        Assert.Empty(ldap.Values(VpnDn, "member"));
    }

    [Fact]
    public async Task Removing_the_primary_group_is_explained()
    {
        var (writer, ldap) = Create();
        ldap.FailOn["Modify:member"] = new LdapOperationException(LdapResultCode.UnwillingToPerform, "00000057: unwilling");

        var ex = await Assert.ThrowsAsync<DirectoryWriteException>(() => writer.RemoveGroupMemberAsync(Vpn, Anna));

        Assert.Contains("primary group", ex.Message);
    }

    [Fact]
    public async Task Access_denied_points_to_delegation()
    {
        var (writer, ldap) = Create();
        ldap.FailOn["Modify:userAccountControl"] = new LdapOperationException(LdapResultCode.InsufficientAccessRights, "00002098: Insufficient access");

        var ex = await Assert.ThrowsAsync<DirectoryWriteException>(() => writer.SetEnabledAsync(Anna, false));

        Assert.Contains("Access denied in Active Directory when trying to disable the account", ex.Message);
        Assert.Contains("adminCount", ex.Message);
    }

    [Fact]
    public async Task Proxy_addresses_are_added_once_as_secondary_smtp()
    {
        var (writer, ldap) = Create();

        await writer.AddProxyAddressesAsync(Anna, ["anna.a@contoso.com", "smtp:ANNA@contoso.com", "anna.a@contoso.com"]);

        Assert.Equal(["SMTP:anna@contoso.com", "smtp:anna.a@contoso.com"], ldap.Values(AnnaDn, "proxyAddresses"));
    }

    [Fact]
    public async Task Move_keeps_the_rdn_and_checks_the_target()
    {
        var (writer, ldap) = Create();

        await writer.MoveAsync(Anna, Leavers);
        await writer.MoveAsync(Anna, Leavers);
        var missing = await Assert.ThrowsAsync<DirectoryWriteException>(() => writer.MoveAsync(Anna, "OU=Gone,DC=corp,DC=contoso,DC=com"));

        Assert.True(ldap.Exists("CN=Anna Andersson," + Leavers));
        Assert.Single(ldap.Log, l => l.StartsWith("Move", StringComparison.Ordinal));
        Assert.Contains("does not exist", missing.Message);
    }

    [Fact]
    public async Task Lockout_is_read_from_the_computed_attribute()
    {
        var (writer, _) = Create();

        Assert.True(await writer.IsLockedOutAsync(Anna));
        Assert.Null(await writer.IsLockedOutAsync(new OnPremisesObject(BossSid)));
    }

    [Fact]
    public async Task Connect_failures_are_reported_and_not_retried_for_a_minute()
    {
        var clock = new ManualClock();
        var attempts = 0;
        var writer = new ActiveDirectoryWriter(
            () =>
            {
                attempts++;
                throw new LdapUnavailableException("Cannot connect to Active Directory (the current domain): server down.");
            },
            clock);

        var first = await Assert.ThrowsAsync<DirectoryWriteException>(() => writer.UnlockAsync(Anna));
        Assert.Null(await writer.IsLockedOutAsync(Anna));
        clock.Advance(ActiveDirectoryWriter.RetryConnectAfter);
        await Assert.ThrowsAsync<DirectoryWriteException>(() => writer.UnlockAsync(Anna));

        Assert.Contains("Cannot connect", first.Message);
        Assert.Equal(2, attempts);
    }

    [Fact]
    public async Task A_dropped_connection_is_reopened_on_the_next_call()
    {
        var sessions = new List<FakeLdapSession>();
        var writer = new ActiveDirectoryWriter(() =>
        {
            var s = new FakeLdapSession();
            s.AddObject(AnnaDn, AnnaSid);
            sessions.Add(s);
            return s;
        });

        await writer.UnlockAsync(Anna);
        sessions[0].FailOn["Modify:lockoutTime"] = new LdapUnavailableException("The connection to Active Directory dropped.");
        var dropped = await Assert.ThrowsAsync<DirectoryWriteException>(() => writer.UnlockAsync(Anna));
        await writer.UnlockAsync(Anna);

        Assert.Contains("dropped", dropped.Message);
        Assert.Equal(2, sessions.Count);
        Assert.True(sessions[0].Disposed);
        writer.Dispose();
        Assert.True(sessions[1].Disposed);
    }

    private sealed class ManualClock : TimeProvider
    {
        private DateTimeOffset _now = new(2026, 12, 18, 12, 0, 0, TimeSpan.Zero);

        public override DateTimeOffset GetUtcNow() => _now;

        public void Advance(TimeSpan by) => _now += by;
    }
}
