using WinAdm.Core.Model;

namespace WinAdm.Core.Abstractions;

/// <summary>
/// Read access to one connected environment (a tenant plus its AD forest, if any).
/// The real implementation merges Graph, LDAP and Exchange; the demo one serves made-up data.
/// </summary>
public interface IDirectoryProvider
{
    Task<IReadOnlyList<DirectoryObject>> LoadAllAsync(CancellationToken cancellationToken = default);

    Task<UserDetails?> GetUserDetailsAsync(string userId, CancellationToken cancellationToken = default);
}
