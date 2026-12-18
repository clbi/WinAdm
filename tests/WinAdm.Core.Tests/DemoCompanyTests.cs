using WinAdm.Demo;

namespace WinAdm.Core.Tests;

public sealed class DemoCompanyTests
{
    [Fact]
    public void Fabrikam_matches_the_original_demo_constants()
    {
        var c = DemoCompany.Fabrikam;

        Assert.Equal(DemoData.TenantName, c.TenantName);
        Assert.Equal(DemoData.Domain, c.Domain);
        Assert.Equal(DemoData.ForestName, c.ForestName);
        Assert.Equal(DemoData.LeaversOu, c.LeaversOu);
        Assert.Equal(DemoOnboardingCatalog.UsersOu, c.UsersOu);
    }

    [Fact]
    public void Default_demo_data_is_unchanged_by_companies()
    {
        Assert.Equal(new DemoData().Users, new DemoData(DemoCompany.Fabrikam).Users);
    }

    [Fact]
    public void Northwind_lives_in_its_own_domain_and_forest()
    {
        var data = new DemoData(DemoCompany.Northwind);

        Assert.Equal(DemoCompany.Northwind.UserCount, data.Users.Count);
        Assert.All(data.Users, u => Assert.EndsWith("@northwind.example", u.UserPrincipalName));
        Assert.All(data.Users.Select(u => data.GetDetails(u.Id)!.DistinguishedName).OfType<string>(),
            dn => Assert.EndsWith("OU=Users,OU=Northwind Traders,DC=ad,DC=northwind,DC=example", dn));
        Assert.All(data.Devices.Where(d => d.Id.EndsWith("-pc")), d => Assert.StartsWith("NWT-PC-", d.DisplayName));
    }

    [Fact]
    public async Task Northwind_templates_point_at_its_own_ous_and_domains()
    {
        var data = new DemoData(DemoCompany.Northwind);
        var catalog = new DemoOnboardingCatalog(data);
        var ous = await catalog.ListOrganizationalUnitsAsync();
        var domains = await catalog.ListDomainsAsync();

        var templates = DemoTemplates.For(DemoCompany.Northwind);

        Assert.All(templates.Where(t => t.OrganizationalUnit is not null), t => Assert.Contains(t.OrganizationalUnit, ous));
        Assert.All(templates, t => Assert.Contains(t.Naming.Domain, domains));
    }

    [Fact]
    public void Unknown_company_key_falls_back_to_fabrikam()
    {
        Assert.Same(DemoCompany.Fabrikam, DemoCompany.Find(null));
        Assert.Same(DemoCompany.Northwind, DemoCompany.Find("NORTHWIND"));
        Assert.Same(DemoCompany.Fabrikam, DemoCompany.Find("nope"));
    }
}
