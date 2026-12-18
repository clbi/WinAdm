using WinAdm.Core.Abstractions;
using WinAdm.Core.Configuration;

namespace WinAdm.Core.Profiles;

/// <summary>Builds the first customer list the first time WinAdm runs with profiles.</summary>
public static class ProfileSeeder
{
    /// <summary>Id of the profile made from settings.json. It keeps using the folders WinAdm used before profiles existed.</summary>
    public const string SettingsProfileId = "default";

    /// <summary>
    /// The tenant from settings.json (if it is a valid live configuration) followed by <paramref name="demoProfiles"/>.
    /// The settings tenant is opened first, so an existing install starts where it did before.
    /// </summary>
    public static ProfileList Seed(WinAdmSettings settings, IEnumerable<ConnectionProfile> demoProfiles)
    {
        var profiles = new List<ConnectionProfile>();
        if (settings.Mode == ConnectionMode.Live && settings.Validate().Count == 0)
        {
            profiles.Add(ConnectionProfile.FromSettings(SettingsProfileId, settings.Entra.TenantId, settings));
        }

        profiles.AddRange(demoProfiles);
        return new ProfileList(profiles, profiles.FirstOrDefault()?.Id);
    }
}
