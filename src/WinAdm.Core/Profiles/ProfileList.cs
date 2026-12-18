namespace WinAdm.Core.Profiles;

/// <summary>Everything in profiles.json: the customers and the one used last, which WinAdm opens at start.</summary>
public sealed record ProfileList(IReadOnlyList<ConnectionProfile> Profiles, string? LastUsedId)
{
    public static ProfileList Empty { get; } = new([], null);

    public ConnectionProfile? LastUsed => Profiles.FirstOrDefault(p => p.Id == LastUsedId) ?? Profiles.FirstOrDefault();
}

public interface IProfileStore
{
    Task<ProfileList> LoadAsync(CancellationToken cancellationToken = default);

    Task SaveAsync(ProfileList profiles, CancellationToken cancellationToken = default);
}
