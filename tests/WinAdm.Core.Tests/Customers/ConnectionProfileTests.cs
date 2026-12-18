using WinAdm.Composition;
using WinAdm.Core.Abstractions;
using WinAdm.Core.Configuration;
using WinAdm.Core.Profiles;
using WinAdm.Core.Roles;

namespace WinAdm.Core.Tests.Customers;

public sealed class ConnectionProfileTests : IDisposable
{
    private const string ClientId = "aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee";
    private readonly string _root = Path.Combine(Path.GetTempPath(), "winadm-profiles-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, recursive: true);
        }
    }

    private static ConnectionProfile Live(string name = "Contoso") => new()
    {
        Id = ConnectionProfile.NewId(),
        Name = name,
        Mode = ConnectionMode.Live,
        ClientId = ClientId,
        TenantId = "contoso.onmicrosoft.com",
        ForestName = "corp.contoso.com",
    };

    [Fact]
    public void Valid_live_profile_maps_to_live_settings()
    {
        var profile = Live();

        Assert.Empty(profile.Validate());
        var settings = profile.ToSettings();
        Assert.Equal(ConnectionMode.Live, settings.Mode);
        Assert.Equal(ClientId, settings.Entra.ClientId);
        Assert.Equal("contoso.onmicrosoft.com", settings.Entra.TenantId);
    }

    [Fact]
    public void Forest_and_leavers_ou_become_the_ad_settings_and_roles_are_shared()
    {
        var roles = new RoleSettings { AdminGroups = ["SG-WinAdm-Admins"] };
        var profile = Live() with { UseLdaps = true, LeaversOu = "OU=Leavers,DC=corp,DC=contoso,DC=com" };

        var settings = profile.ToSettings(roles);

        Assert.Equal("corp.contoso.com", settings.ActiveDirectory.Server);
        Assert.True(settings.ActiveDirectory.UseLdaps);
        Assert.Equal(profile.LeaversOu, settings.ActiveDirectory.LeaversOu);
        Assert.Same(roles, settings.Roles);
        Assert.Contains((Live() with { LeaversOu = "Leavers" }).Validate(), e => e.Contains("LeaversOu"));
    }

    [Fact]
    public void Live_profile_needs_name_tenant_client_id_and_a_dns_forest()
    {
        var errors = new ConnectionProfile { Id = "x", Name = " ", Mode = ConnectionMode.Live, ForestName = "not a forest" }.Validate();

        Assert.Contains(errors, e => e.Contains("name", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(errors, e => e.Contains("TenantId"));
        Assert.Contains(errors, e => e.Contains("ClientId"));
        Assert.Contains(errors, e => e.Contains("forest", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void Demo_profiles_are_valid_and_one_per_company()
    {
        Assert.Equal(2, DemoProfiles.All.Count);
        Assert.All(DemoProfiles.All, p => Assert.Empty(p.Validate()));
        Assert.Equal(DemoProfiles.All.Count, DemoProfiles.All.Select(p => p.DemoCompany).Distinct().Count());
        Assert.Contains(DemoProfiles.All, p => p.Id == DemoProfiles.FabrikamId);
    }

    [Fact]
    public void Seed_puts_the_settings_tenant_first_and_opens_it()
    {
        var settings = new WinAdmSettings
        {
            Mode = ConnectionMode.Live,
            Entra = new EntraSettings { ClientId = ClientId, TenantId = "contoso.com" },
            ActiveDirectory = new ActiveDirectorySettings { Server = "corp.contoso.com", LeaversOu = "OU=Leavers,DC=corp,DC=contoso,DC=com" },
        };

        var list = ProfileSeeder.Seed(settings, DemoProfiles.All);

        Assert.Equal(3, list.Profiles.Count);
        Assert.Equal(ProfileSeeder.SettingsProfileId, list.LastUsed!.Id);
        Assert.Equal("contoso.com", list.LastUsed.Name);
        Assert.Equal(ClientId, list.LastUsed.ClientId);
        Assert.Equal("corp.contoso.com", list.LastUsed.ForestName);
        Assert.Equal(settings.ActiveDirectory.LeaversOu, list.LastUsed.LeaversOu);
    }

    [Fact]
    public void Seed_skips_demo_and_incomplete_settings()
    {
        Assert.Equal(DemoProfiles.FabrikamId, ProfileSeeder.Seed(new WinAdmSettings(), DemoProfiles.All).LastUsed!.Id);
        Assert.Equal(2, ProfileSeeder.Seed(new WinAdmSettings { Mode = ConnectionMode.Live }, DemoProfiles.All).Profiles.Count);
    }

    [Fact]
    public async Task Json_store_round_trips_and_starts_empty()
    {
        var store = new JsonProfileStore(Path.Combine(_root, "profiles.json"));
        Assert.Empty((await store.LoadAsync()).Profiles);

        var contoso = Live();
        await store.SaveAsync(new ProfileList([contoso, .. DemoProfiles.All], contoso.Id));
        var loaded = await new JsonProfileStore(store.Path).LoadAsync();

        Assert.Equal([contoso, .. DemoProfiles.All], loaded.Profiles);
        Assert.Equal(contoso, loaded.LastUsed);
        Assert.Contains("\"mode\": \"Live\"", await File.ReadAllTextAsync(store.Path));
    }

    [Fact]
    public async Task Json_store_reports_a_broken_file()
    {
        Directory.CreateDirectory(_root);
        var path = Path.Combine(_root, "profiles.json");
        await File.WriteAllTextAsync(path, "{ not json");

        var ex = await Assert.ThrowsAsync<InvalidDataException>(() => new JsonProfileStore(path).LoadAsync());
        Assert.Contains("profiles.json", ex.Message);
    }

    [Fact]
    public void Each_added_customer_gets_its_own_folders_and_existing_ones_keep_theirs()
    {
        var paths = new WinAdmPaths(Path.Combine(_root, "local"), Path.Combine(_root, "roaming"));
        var contoso = Live();

        Assert.Same(paths, paths.For(DemoProfiles.All.Single(p => p.Id == DemoProfiles.FabrikamId)));
        Assert.Same(paths, paths.For(contoso with { Id = ProfileSeeder.SettingsProfileId }));
        var own = paths.For(contoso);
        Assert.Equal(Path.Combine(paths.LocalData, "Profiles", contoso.Id), own.LocalData);
        Assert.Equal(Path.Combine(paths.RoamingData, "Profiles", contoso.Id), own.RoamingData);
        Assert.Equal(Path.Combine(paths.RoamingData, "profiles.json"), paths.Profiles);
    }
}
