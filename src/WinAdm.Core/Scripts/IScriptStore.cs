namespace WinAdm.Core.Scripts;

/// <summary>Where custom scripts are kept. One store per tenant, on the admin's machine.</summary>
public interface IScriptStore
{
    /// <summary>All scripts, sorted by name.</summary>
    Task<IReadOnlyList<CustomScript>> ListAsync(CancellationToken cancellationToken = default);

    Task<CustomScript?> GetAsync(string id, CancellationToken cancellationToken = default);

    Task SaveAsync(CustomScript script, CancellationToken cancellationToken = default);

    Task DeleteAsync(string id, CancellationToken cancellationToken = default);
}
