using WinAdm.Core.Abstractions;
using WinAdm.Core.Model;
using WinAdm.Core.Operations;
using WinAdm.Demo;

namespace WinAdm.Core.Tests;

public class QuickActionTests
{
    private static readonly Session Session = new("admin@fab.example", "Admin", "Fabrikam", null, ConnectionMode.Demo);

    private readonly DemoData _data = new();
    private readonly DemoDirectoryWriter _writer;
    private readonly InMemoryAuditLog _log = new();
    private readonly OperationRunner _runner;

    public QuickActionTests()
    {
        _writer = new DemoDirectoryWriter(_data, TimeProvider.System);
        _runner = new OperationRunner(_log, TimeProvider.System);
    }

    private UserDetails First(Func<UserDetails, bool> predicate) => _data.Users.Select(u => _data.GetDetails(u.Id)!).First(predicate);

    [Fact]
    public async Task Disable_previews_then_applies_and_is_audited()
    {
        var user = First(d => d.Summary.Enabled);
        var action = new SetAccountEnabledAction(_writer, user, enabled: false);

        var preview = await action.PreviewAsync();
        var change = Assert.Single(preview);
        Assert.Equal(("Yes", "No"), (change.Before, change.After));
        Assert.True(_data.GetDetails(user.Summary.Id)!.Summary.Enabled);

        var result = await _runner.RunAsync(action, Session);

        Assert.True(result.Succeeded);
        Assert.False(_data.GetDetails(user.Summary.Id)!.Summary.Enabled);
        var entry = Assert.Single(await _log.ReadAsync());
        Assert.Equal("Disable account", entry.Operation);
        Assert.Equal(preview, entry.Changes);
    }

    [Fact]
    public async Task Action_that_changes_nothing_previews_empty_and_does_not_write()
    {
        var user = First(d => !d.Summary.Enabled);
        var action = new SetAccountEnabledAction(_writer, user, enabled: false);

        Assert.Empty(await action.PreviewAsync());
        var result = await action.ExecuteAsync();

        Assert.True(result.Succeeded);
        Assert.Empty(result.Applied);
    }

    [Fact]
    public async Task Reset_password_never_puts_the_password_in_preview_or_audit()
    {
        var user = First(d => d.Summary.Enabled);
        var action = new ResetPasswordAction(_writer, user);

        var result = await _runner.RunAsync(action, Session);

        Assert.True(result.Succeeded);
        Assert.True(_writer.MustChangePassword(user.Summary.Id));
        var entry = Assert.Single(await _log.ReadAsync());
        Assert.DoesNotContain(entry.Changes, c => c.After == action.NewPassword || c.Before == action.NewPassword);
    }

    [Fact]
    public async Task Writer_rejection_becomes_a_failed_result()
    {
        var user = First(d => d.Summary.Enabled);
        var result = await new ResetPasswordAction(_writer, user, password: "short").ExecuteAsync();

        Assert.False(result.Succeeded);
        Assert.Contains("at least", result.Error);
    }

    [Fact]
    public async Task Unlock_only_applies_to_locked_ad_users()
    {
        var locked = First(d => d.LockedOut);
        Assert.Single(await new UnlockAccountAction(_writer, locked).PreviewAsync());
        Assert.True((await new UnlockAccountAction(_writer, locked).ExecuteAsync()).Succeeded);
        Assert.False(_data.GetDetails(locked.Summary.Id)!.LockedOut);

        var cloud = First(d => d.Summary.Source == DirectorySource.EntraId);
        var blocked = new UnlockAccountAction(_writer, cloud);
        Assert.NotNull(blocked.BlockedReason);
        Assert.Empty(await blocked.PreviewAsync());
        Assert.False((await blocked.ExecuteAsync()).Succeeded);
    }

    [Fact]
    public async Task Revoke_sessions_runs()
    {
        var user = First(_ => true);
        Assert.True((await _runner.RunAsync(new RevokeSessionsAction(_writer, user), Session)).Succeeded);
        Assert.NotNull(_writer.SessionsRevokedAt(user.Summary.Id));
    }

    [Fact]
    public async Task Add_and_remove_group()
    {
        var user = First(d => d.Summary.Source == DirectorySource.Hybrid && d.Groups.All(g => g.Id != "grp-vpn"));
        var vpn = _data.GetGroup("grp-vpn")!;

        Assert.True((await new AddToGroupAction(_writer, user, vpn).ExecuteAsync()).Succeeded);
        var after = _data.GetDetails(user.Summary.Id)!;
        Assert.Contains(after.Groups, g => g.Id == vpn.Id);
        Assert.Empty(await new AddToGroupAction(_writer, after, vpn).PreviewAsync());

        var remove = new RemoveFromGroupAction(_writer, after, vpn);
        Assert.Single(await remove.PreviewAsync());
        Assert.True((await remove.ExecuteAsync()).Succeeded);
        Assert.DoesNotContain(_data.GetDetails(user.Summary.Id)!.Groups, g => g.Id == vpn.Id);
    }

    [Fact]
    public void Cloud_user_cannot_be_added_to_ad_group()
    {
        var cloud = First(d => d.Summary.Source == DirectorySource.EntraId);
        Assert.NotNull(new AddToGroupAction(_writer, cloud, _data.GetGroup("grp-vpn")!).BlockedReason);
    }

    [Fact]
    public void Generated_passwords_meet_complexity()
    {
        for (var i = 0; i < 50; i++)
        {
            var p = PasswordGenerator.Generate();
            Assert.Equal(16, p.Length);
            Assert.Contains(p, char.IsUpper);
            Assert.Contains(p, char.IsLower);
            Assert.Contains(p, char.IsDigit);
            Assert.Contains(p, c => !char.IsLetterOrDigit(c));
        }
    }
}
