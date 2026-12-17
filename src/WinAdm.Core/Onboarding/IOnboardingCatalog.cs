namespace WinAdm.Core.Onboarding;

/// <summary>A license the tenant owns, with how many are still free.</summary>
public sealed record AvailableLicense(string SkuId, string Name, int Available);

/// <summary>The choices a template editor offers that are not directory objects: OUs, licenses and domains.</summary>
public interface IOnboardingCatalog
{
    /// <summary>Distinguished names of OUs that can hold user accounts. Empty for cloud-only tenants.</summary>
    Task<IReadOnlyList<string>> ListOrganizationalUnitsAsync(CancellationToken cancellationToken = default);

    Task<IReadOnlyList<AvailableLicense>> ListLicensesAsync(CancellationToken cancellationToken = default);

    /// <summary>Verified domains that can be used in UPNs and mail addresses. The default domain comes first.</summary>
    Task<IReadOnlyList<string>> ListDomainsAsync(CancellationToken cancellationToken = default);
}
