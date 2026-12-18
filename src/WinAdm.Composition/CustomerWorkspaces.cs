using Microsoft.Extensions.DependencyInjection;
using WinAdm.Core.Profiles;
using WinAdm.Core.Roles;

namespace WinAdm.Composition;

/// <summary>
/// One service container per customer, kept alive while the app runs. Switching customer picks the container that is
/// already signed in, so the admin does not sign in again; MSAL keeps each customer's tokens in its own cache.
/// </summary>
/// <param name="roles">Who sees which buttons. The same for every customer, from settings.json.</param>
public sealed class CustomerWorkspaces(
    WinAdmPaths paths,
    Action<IServiceCollection, ConnectionProfile>? configure = null,
    Func<IntPtr>? parentWindow = null,
    RoleSettings? roles = null) : IDisposable
{
    private readonly Dictionary<string, (ConnectionProfile Profile, ServiceProvider Services)> _open = [];

    /// <summary>Profiles that have a container right now.</summary>
    public IReadOnlyCollection<string> OpenIds => _open.Keys;

    /// <summary>
    /// The container for <paramref name="profile"/>, built the first time. If the profile was edited since, the old
    /// container is disposed and a new one built, since it may point at another tenant.
    /// </summary>
    /// <exception cref="InvalidOperationException">The profile cannot be connected as it is.</exception>
    public ServiceProvider Get(ConnectionProfile profile, out bool created)
    {
        if (_open.TryGetValue(profile.Id, out var open) && open.Profile == profile)
        {
            created = false;
            return open.Services;
        }

        var errors = profile.Validate();
        if (errors.Count > 0)
        {
            throw new InvalidOperationException($"{profile.Name} cannot be opened: " + string.Join(" ", errors));
        }

        Close(profile.Id);
        var services = new ServiceCollection();
        services.AddWinAdm(profile.ToSettings(roles), paths.For(profile), parentWindow);
        services.AddSingleton(profile);
        configure?.Invoke(services, profile);
        var provider = services.BuildServiceProvider(new ServiceProviderOptions { ValidateOnBuild = true });
        _open[profile.Id] = (profile, provider);
        created = true;
        return provider;
    }

    public ServiceProvider Get(ConnectionProfile profile) => Get(profile, out _);

    /// <summary>Disposes the container of a removed or edited customer.</summary>
    public void Close(string profileId)
    {
        if (_open.Remove(profileId, out var open))
        {
            open.Services.Dispose();
        }
    }

    public void Dispose()
    {
        foreach (var id in _open.Keys.ToList())
        {
            Close(id);
        }
    }
}
