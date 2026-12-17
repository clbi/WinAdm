using WinAdm.Core.Abstractions;
using WinAdm.Core.Model;

namespace WinAdm.Core.Tests.Offboarding;

/// <summary>Records every writer call as text, and throws for calls matching <see cref="FailWhen"/>.</summary>
internal sealed class FakeDirectoryWriter : IDirectoryWriter
{
    public List<string> Calls { get; } = [];

    public Func<string, bool> FailWhen { get; set; } = _ => false;

    private Task Record(string call)
    {
        if (FailWhen(call))
        {
            throw new DirectoryWriteException($"Simulated failure: {call}");
        }

        Calls.Add(call);
        return Task.CompletedTask;
    }

    public Task<string> CreateUserAsync(NewUser user, CancellationToken cancellationToken = default) => throw new NotSupportedException();

    public Task UpdateUserAsync(string userId, UserUpdate update, CancellationToken cancellationToken = default) => throw new NotSupportedException();

    public Task SetEnabledAsync(string userId, bool enabled, CancellationToken cancellationToken = default) => Record($"SetEnabled {userId} {enabled}");

    public Task ResetPasswordAsync(string userId, string newPassword, bool mustChangeAtNextSignIn, CancellationToken cancellationToken = default) => throw new NotSupportedException();

    public Task UnlockAsync(string userId, CancellationToken cancellationToken = default) => throw new NotSupportedException();

    public Task RevokeSessionsAsync(string userId, CancellationToken cancellationToken = default) => Record($"RevokeSessions {userId}");

    public Task AddGroupMemberAsync(string groupId, string userId, CancellationToken cancellationToken = default) => throw new NotSupportedException();

    public Task RemoveGroupMemberAsync(string groupId, string userId, CancellationToken cancellationToken = default) => Record($"RemoveGroupMember {groupId} {userId}");

    public Task AssignLicenseAsync(string userId, string skuId, CancellationToken cancellationToken = default) => throw new NotSupportedException();

    public Task RemoveLicenseAsync(string userId, string skuId, CancellationToken cancellationToken = default) => Record($"RemoveLicense {userId} {skuId}");

    public Task SetMailboxTypeAsync(string userId, MailboxType type, CancellationToken cancellationToken = default) => Record($"SetMailboxType {userId} {type}");

    public Task SetAutoReplyAsync(string userId, string? message, CancellationToken cancellationToken = default) => Record($"SetAutoReply {userId} {message}");

    public Task ConfigureMailboxAsync(string userId, MailboxSettings settings, CancellationToken cancellationToken = default) => throw new NotSupportedException();

    public Task SetForwardingAsync(string userId, string? address, bool keepCopy, CancellationToken cancellationToken = default) => throw new NotSupportedException();

    public Task GrantMailboxFullAccessAsync(string userId, string delegateUpn, CancellationToken cancellationToken = default) => Record($"GrantMailboxFullAccess {userId} {delegateUpn}");

    public Task MoveToOrganizationalUnitAsync(string userId, string organizationalUnitDn, CancellationToken cancellationToken = default) => Record($"MoveToOU {userId} {organizationalUnitDn}");
}

internal static class TestUsers
{
    public const string LeaversOu = "OU=Leavers,OU=Fabrikam,DC=corp,DC=fabrikam,DC=example";

    public static UserDetails Hybrid(bool enabled = true, string mailboxType = "UserMailbox") => new(
        new UserSummary("usr-1", "Anna Berg", DirectorySource.Hybrid, "anna.berg@fab.example", "annber", "anna.berg@fab.example", "Finance", "Controller", enabled),
        "CN=Anna Berg,OU=Finance,OU=Users,OU=Fabrikam,DC=corp,DC=fabrikam,DC=example",
        Manager: null,
        Office: "Stockholm",
        MobilePhone: null,
        LockedOut: false,
        PasswordLastSet: null,
        LastSignIn: null,
        SyncStatus: SyncStatus.InSync,
        Groups:
        [
            new GroupSummary("grp-finance", "SG-Finance", DirectorySource.Hybrid, GroupType.Security, null, null, 10),
            new GroupSummary("m365-finance", "Finance Team", DirectorySource.EntraId, GroupType.Microsoft365, "finance@fab.example", null, 10),
        ],
        Licenses: [new License("sku-e3", "Microsoft 365 E3"), new License("sku-ems", "EMS E5")],
        MfaMethods: [],
        Mailbox: new MailboxInfo("anna.berg@fab.example", [], mailboxType, false, null),
        Devices: []);

    public static UserDetails CloudOnly() => Hybrid() with
    {
        Summary = Hybrid().Summary with { Id = "usr-2", Source = DirectorySource.EntraId, SamAccountName = null },
        DistinguishedName = null,
    };
}
