using WinAdm.Core.Abstractions;
using WinAdm.Core.Configuration;

namespace WinAdm.Graph.Tests;

public class WinAdmSettingsTests
{
    [Fact]
    public void Demo_is_the_default_and_needs_nothing()
    {
        var settings = new WinAdmSettings();

        Assert.Equal(ConnectionMode.Demo, settings.Mode);
        Assert.Empty(settings.Validate());
    }

    [Fact]
    public void Live_requires_a_client_id()
    {
        var settings = new WinAdmSettings { Mode = ConnectionMode.Live };

        Assert.Contains(settings.Validate(), e => e.Contains("ClientId is missing", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("organizations", true)]
    [InlineData("11111111-2222-3333-4444-555555555555", true)]
    [InlineData("contoso.onmicrosoft.com", true)]
    [InlineData("common", false)]
    [InlineData("consumers", false)]
    [InlineData("", false)]
    [InlineData("not a tenant", false)]
    public void Tenant_must_be_a_work_tenant(string tenant, bool valid)
    {
        var settings = new WinAdmSettings
        {
            Mode = ConnectionMode.Live,
            Entra = new EntraSettings { ClientId = "aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee", TenantId = tenant },
        };

        Assert.Equal(valid, settings.Validate().Count == 0);
    }

    [Fact]
    public void Client_id_must_be_a_guid()
    {
        var settings = new WinAdmSettings { Mode = ConnectionMode.Live, Entra = new EntraSettings { ClientId = "WinAdm" } };

        Assert.Contains(settings.Validate(), e => e.Contains("not a GUID", StringComparison.Ordinal));
    }

    [Fact]
    public void Active_directory_is_on_by_default_and_the_leavers_ou_must_be_a_dn()
    {
        var settings = new WinAdmSettings
        {
            Mode = ConnectionMode.Live,
            Entra = new EntraSettings { ClientId = "aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee", TenantId = "contoso.com" },
        };
        Assert.True(settings.ActiveDirectory.Enabled);
        Assert.Empty(settings.Validate());

        settings.ActiveDirectory.LeaversOu = "Leavers";
        Assert.Contains(settings.Validate(), e => e.Contains("LeaversOu", StringComparison.Ordinal));
    }
}
