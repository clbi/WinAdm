using WinAdm.Core.Abstractions;

namespace WinAdm.Core.Tests;

/// <summary>Records every write. Set <see cref="FailOn"/> to make one call throw.</summary>
internal sealed class RecordingWriter : IDirectoryWriter
{
    public List<string> Calls { get; } = [];

    public NewUser? Created { get; private set; }

    public string? FailOn { get; set; }

    private Task Record(string call)
    {
        Calls.Add(call);
        if (FailOn is not null && call.StartsWith(FailOn, StringComparison.Ordinal))
        {
            throw new DirectoryWriteException("simulated failure");
        }

        return Task.CompletedTask;
    }

    public async Task<string> CreateUserAsync(NewUser user, CancellationToken cancellationToken = default)
    {
        await Record($"create {user.UserPrincipalName}");
        Created = user;
        return "new-id";
    }

    public Task AddGroupMemberAsync(string groupId, string userId, CancellationToken cancellationToken = default) => Record($"group {groupId} {userId}");

    public Task AssignLicenseAsync(string userId, string skuId, CancellationToken cancellationToken = default) => Record($"license {skuId} {userId}");

    public Task ConfigureMailboxAsync(string userId, MailboxSettings settings, CancellationToken cancellationToken = default) =>
        Record($"mailbox {userId} {string.Join(",", settings.Aliases)}");

    public Task UpdateUserAsync(string userId, UserUpdate update, CancellationToken cancellationToken = default) => throw new NotSupportedException();

    public Task SetEnabledAsync(string userId, bool enabled, CancellationToken cancellationToken = default) => throw new NotSupportedException();

    public Task ResetPasswordAsync(string userId, string newPassword, bool mustChangeAtNextSignIn, CancellationToken cancellationToken = default) => throw new NotSupportedException();

    public Task UnlockAsync(string userId, CancellationToken cancellationToken = default) => throw new NotSupportedException();

    public Task RevokeSessionsAsync(string userId, CancellationToken cancellationToken = default) => throw new NotSupportedException();

    public Task RemoveGroupMemberAsync(string groupId, string userId, CancellationToken cancellationToken = default) => throw new NotSupportedException();

    public Task RemoveLicenseAsync(string userId, string skuId, CancellationToken cancellationToken = default) => throw new NotSupportedException();

    public Task SetMailboxTypeAsync(string userId, MailboxType type, CancellationToken cancellationToken = default) => throw new NotSupportedException();

    public Task SetAutoReplyAsync(string userId, string? message, CancellationToken cancellationToken = default) => throw new NotSupportedException();

    public Task SetForwardingAsync(string userId, string? address, bool keepCopy, CancellationToken cancellationToken = default) => throw new NotSupportedException();

    public Task GrantMailboxFullAccessAsync(string userId, string delegateUpn, CancellationToken cancellationToken = default) => throw new NotSupportedException();

    public Task MoveToOrganizationalUnitAsync(string userId, string organizationalUnitDn, CancellationToken cancellationToken = default) => throw new NotSupportedException();
}
