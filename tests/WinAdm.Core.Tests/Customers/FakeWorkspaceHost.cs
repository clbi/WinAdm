using WinAdm.Core.Profiles;
using WinAdm.Presentation.ViewModels.Customers;

namespace WinAdm.Core.Tests.Customers;

internal sealed class FakeWorkspaceHost : ICustomerWorkspaceHost
{
    public List<string> Activated { get; } = [];

    public List<string> Closed { get; } = [];

    /// <summary>Profiles whose workspace fails to open.</summary>
    public HashSet<string> Broken { get; } = [];

    public Task ActivateAsync(ConnectionProfile profile)
    {
        if (Broken.Contains(profile.Id))
        {
            throw new InvalidOperationException($"{profile.Name} is broken");
        }

        Activated.Add(profile.Id);
        return Task.CompletedTask;
    }

    public void Close(string profileId) => Closed.Add(profileId);
}

internal sealed class MemoryProfileStore(ProfileList? initial = null) : IProfileStore
{
    public ProfileList Saved { get; private set; } = initial ?? ProfileList.Empty;

    public int SaveCount { get; private set; }

    public Task<ProfileList> LoadAsync(CancellationToken cancellationToken = default) => Task.FromResult(Saved);

    public Task SaveAsync(ProfileList profiles, CancellationToken cancellationToken = default)
    {
        Saved = profiles;
        SaveCount++;
        return Task.CompletedTask;
    }
}
