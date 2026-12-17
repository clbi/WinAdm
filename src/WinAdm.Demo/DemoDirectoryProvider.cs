using WinAdm.Core.Abstractions;
using WinAdm.Core.Model;

namespace WinAdm.Demo;

/// <summary>Serves <see cref="DemoData"/> with a small artificial delay, so loading states show in the UI.</summary>
public sealed class DemoDirectoryProvider(DemoData data, TimeSpan? latency = null) : IDirectoryProvider
{
    private readonly TimeSpan _latency = latency ?? TimeSpan.FromMilliseconds(300);

    public async Task<IReadOnlyList<DirectoryObject>> LoadAllAsync(CancellationToken cancellationToken = default)
    {
        await Task.Delay(_latency, cancellationToken).ConfigureAwait(false);
        return [.. data.Users, .. data.Groups, .. data.Devices];
    }

    public async Task<UserDetails?> GetUserDetailsAsync(string userId, CancellationToken cancellationToken = default)
    {
        await Task.Delay(_latency / 3, cancellationToken).ConfigureAwait(false);
        return data.GetDetails(userId);
    }
}
