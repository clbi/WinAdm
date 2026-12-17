using WinAdm.Core.Abstractions;
using WinAdm.Core.Model;
using WinAdm.Demo;

namespace WinAdm.Core.Tests;

public class DemoDirectoryWriterTests
{
    private readonly DemoData _data = new();
    private readonly DemoDirectoryWriter _writer;

    public DemoDirectoryWriterTests() => _writer = new DemoDirectoryWriter(_data, TimeProvider.System);

    private UserDetails Hybrid => _data.Users.Where(u => u.Source == DirectorySource.Hybrid).Select(u => _data.GetDetails(u.Id)!).First();

    private UserDetails CloudOnly => _data.Users.Where(u => u.Source == DirectorySource.EntraId).Select(u => _data.GetDetails(u.Id)!).First();

    [Fact]
    public async Task Disable_and_enable_change_the_summary_seen_by_search()
    {
        var user = Hybrid;
        await _writer.SetEnabledAsync(user.Summary.Id, false);
        Assert.False(_data.Users.Single(u => u.Id == user.Summary.Id).Enabled);

        await _writer.SetEnabledAsync(user.Summary.Id, true);
        Assert.True(_data.GetDetails(user.Summary.Id)!.Summary.Enabled);
    }

    [Fact]
    public async Task Reset_password_sets_timestamp_and_must_change_flag()
    {
        var user = Hybrid;
        await _writer.ResetPasswordAsync(user.Summary.Id, "Correct-horse-9", mustChangeAtNextSignIn: true);

        Assert.True(_data.GetDetails(user.Summary.Id)!.PasswordLastSet > user.PasswordLastSet);
        Assert.True(_writer.MustChangePassword(user.Summary.Id));
    }

    [Fact]
    public async Task Short_password_is_rejected()
    {
        await Assert.ThrowsAsync<DirectoryWriteException>(() => _writer.ResetPasswordAsync(Hybrid.Summary.Id, "short", true));
    }

    [Fact]
    public async Task Unlock_clears_lockout_but_not_for_cloud_only_users()
    {
        var locked = _data.Users.Select(u => _data.GetDetails(u.Id)!).First(d => d.LockedOut);
        await _writer.UnlockAsync(locked.Summary.Id);
        Assert.False(_data.GetDetails(locked.Summary.Id)!.LockedOut);

        await Assert.ThrowsAsync<DirectoryWriteException>(() => _writer.UnlockAsync(CloudOnly.Summary.Id));
    }

    [Fact]
    public async Task Group_membership_updates_user_and_member_count()
    {
        var user = Hybrid;
        var vpn = _data.GetGroup("grp-vpn")!;
        await _writer.RemoveGroupMemberAsync("grp-vpn", user.Summary.Id);
        var before = _data.GetGroup("grp-vpn")!.MemberCount;

        await _writer.AddGroupMemberAsync("grp-vpn", user.Summary.Id);
        await _writer.AddGroupMemberAsync("grp-vpn", user.Summary.Id);

        Assert.Contains(_data.GetDetails(user.Summary.Id)!.Groups, g => g.Id == vpn.Id);
        Assert.Equal(before + 1, _data.GetGroup("grp-vpn")!.MemberCount);

        await _writer.RemoveGroupMemberAsync("grp-vpn", user.Summary.Id);
        Assert.DoesNotContain(_data.GetDetails(user.Summary.Id)!.Groups, g => g.Id == vpn.Id);
        Assert.Equal(before, _data.GetGroup("grp-vpn")!.MemberCount);
    }

    [Fact]
    public async Task Cloud_only_user_cannot_join_an_ad_only_group()
    {
        await Assert.ThrowsAsync<DirectoryWriteException>(() => _writer.AddGroupMemberAsync("grp-vpn", CloudOnly.Summary.Id));
    }

    [Fact]
    public async Task Unknown_ids_throw()
    {
        await Assert.ThrowsAsync<DirectoryWriteException>(() => _writer.SetEnabledAsync("nope", false));
        await Assert.ThrowsAsync<DirectoryWriteException>(() => _writer.AddGroupMemberAsync("nope", Hybrid.Summary.Id));
    }

    [Fact]
    public async Task Revoke_sessions_is_recorded()
    {
        var user = Hybrid;
        Assert.Null(_writer.SessionsRevokedAt(user.Summary.Id));
        await _writer.RevokeSessionsAsync(user.Summary.Id);
        Assert.NotNull(_writer.SessionsRevokedAt(user.Summary.Id));
    }

    [Fact]
    public async Task Create_user_appears_in_directory_with_mailbox()
    {
        var id = await _writer.CreateUserAsync(new NewUser("Test Person", "Test", "Person", "test.person@fabrikam.example", "tesper",
            "IT", "Engineer", "Stockholm", null, null, "Welcome-2026!", true, DirectorySource.Hybrid, null, Mail: "tp@fabrikam.example"));

        var details = _data.GetDetails(id)!;
        Assert.Contains(_data.Users, u => u.Id == id);
        Assert.Equal(SyncStatus.PendingSync, details.SyncStatus);
        Assert.Equal("tp@fabrikam.example", details.Mailbox!.PrimarySmtpAddress);
        Assert.Equal("tp@fabrikam.example", details.Summary.Mail);
        Assert.True(_writer.MustChangePassword(id));

        await _writer.ConfigureMailboxAsync(id, new MailboxSettings(["test@fabrikam.example"], "en-US", null, false));
        Assert.Contains("smtp:test@fabrikam.example", _data.GetDetails(id)!.Mailbox!.Aliases);
    }

    [Fact]
    public async Task Duplicate_upn_is_rejected()
    {
        var existing = Hybrid.Summary.UserPrincipalName;
        await Assert.ThrowsAsync<DirectoryWriteException>(() => _writer.CreateUserAsync(new NewUser("X", "X", "Y", existing, null,
            null, null, null, null, null, "Welcome-2026!", true, DirectorySource.EntraId, null)));
    }

    [Fact]
    public async Task Licenses_mailbox_and_ou_changes_apply()
    {
        var user = Hybrid;
        var f3 = DemoData.AvailableLicenses.Single(l => l.Name.Contains("F3"));
        await _writer.AssignLicenseAsync(user.Summary.Id, f3.SkuId);
        Assert.Contains(_data.GetDetails(user.Summary.Id)!.Licenses, l => l.SkuId == f3.SkuId);
        await _writer.RemoveLicenseAsync(user.Summary.Id, f3.SkuId);
        Assert.DoesNotContain(_data.GetDetails(user.Summary.Id)!.Licenses, l => l.SkuId == f3.SkuId);

        await _writer.SetMailboxTypeAsync(user.Summary.Id, MailboxType.SharedMailbox);
        await _writer.SetAutoReplyAsync(user.Summary.Id, "Gone");
        await _writer.SetForwardingAsync(user.Summary.Id, "boss@fabrikam.example", keepCopy: true);
        var mailbox = _data.GetDetails(user.Summary.Id)!.Mailbox!;
        Assert.Equal("SharedMailbox", mailbox.Type);
        Assert.True(mailbox.AutoReplyEnabled);
        Assert.Equal("boss@fabrikam.example", mailbox.ForwardingAddress);

        var other = _data.Users.First(u => u.Id != user.Summary.Id).UserPrincipalName;
        await _writer.GrantMailboxFullAccessAsync(user.Summary.Id, other);
        Assert.Contains(other, _writer.MailboxDelegates(user.Summary.Id));

        await _writer.MoveToOrganizationalUnitAsync(user.Summary.Id, "OU=Leavers,DC=corp,DC=fabrikam,DC=example");
        Assert.EndsWith(",OU=Leavers,DC=corp,DC=fabrikam,DC=example", _data.GetDetails(user.Summary.Id)!.DistinguishedName);
        await Assert.ThrowsAsync<DirectoryWriteException>(() => _writer.MoveToOrganizationalUnitAsync(CloudOnly.Summary.Id, "OU=X"));
    }

    [Fact]
    public async Task Update_user_sets_and_clears_attributes()
    {
        var user = Hybrid;
        await _writer.UpdateUserAsync(user.Summary.Id, new UserUpdate(JobTitle: "Boss", Office: ""));
        var d = _data.GetDetails(user.Summary.Id)!;
        Assert.Equal("Boss", d.Summary.JobTitle);
        Assert.Null(d.Office);
        Assert.Equal(user.Summary.Department, d.Summary.Department);
    }
}
