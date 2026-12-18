using WinAdm.Core.Onboarding;

namespace WinAdm.Demo;

/// <summary>OUs, licenses and domains of the demo company.</summary>
public sealed class DemoOnboardingCatalog(DemoData data) : IOnboardingCatalog
{
    /// <summary>The users OU of Fabrikam, the default demo company.</summary>
    public const string UsersOu = "OU=Users,OU=Fabrikam,DC=corp,DC=fabrikam,DC=example";

    public static string DepartmentOu(string department) => DepartmentOu(DemoCompany.Fabrikam, department);

    public static string DepartmentOu(DemoCompany company, string department) => $"OU={department},{company.UsersOu}";

    public Task<IReadOnlyList<string>> ListOrganizationalUnitsAsync(CancellationToken cancellationToken = default)
    {
        IReadOnlyList<string> ous =
        [
            data.Company.UsersOu,
            .. data.Users.Select(u => u.Department).OfType<string>().Distinct().Order(StringComparer.Ordinal).Select(d => DepartmentOu(data.Company, d)),
            $"OU=Contractors,{data.Company.UsersOu}",
        ];
        return Task.FromResult(ous);
    }

    public Task<IReadOnlyList<AvailableLicense>> ListLicensesAsync(CancellationToken cancellationToken = default)
    {
        // The demo tenant has no seat counts; show a plausible number so the editor looks like a real tenant.
        IReadOnlyList<AvailableLicense> licenses = DemoData.AvailableLicenses.Select(l => new AvailableLicense(l.SkuId, l.Name, 25)).ToList();
        return Task.FromResult(licenses);
    }

    public Task<IReadOnlyList<string>> ListDomainsAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<string>>([data.Company.Domain, $"sales.{data.Company.Domain}"]);
}
