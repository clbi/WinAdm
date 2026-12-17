namespace WinAdm.Core.Onboarding;

/// <summary>A catalog with no choices, for connections that cannot list OUs, licenses or domains yet. The editor then takes typed values.</summary>
public sealed class EmptyOnboardingCatalog : IOnboardingCatalog
{
    public Task<IReadOnlyList<string>> ListOrganizationalUnitsAsync(CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<string>>([]);

    public Task<IReadOnlyList<AvailableLicense>> ListLicensesAsync(CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<AvailableLicense>>([]);

    public Task<IReadOnlyList<string>> ListDomainsAsync(CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<string>>([]);
}
