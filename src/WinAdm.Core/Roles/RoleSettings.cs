namespace WinAdm.Core.Roles;

/// <summary>
/// The "Roles" section of the settings. Each list holds group names or object IDs; the signed-in
/// technician gets the highest role whose list contains one of their groups.
/// </summary>
public sealed class RoleSettings
{
    /// <summary>Role used when no group lists are configured. Admin keeps a single-technician install simple.</summary>
    public AppRole Default { get; set; } = AppRole.Admin;

    public List<string> AdminGroups { get; set; } = [];

    public List<string> ServiceDeskGroups { get; set; } = [];

    public List<string> ReaderGroups { get; set; } = [];

    public bool UsesGroups => AdminGroups.Count + ServiceDeskGroups.Count + ReaderGroups.Count > 0;
}

public static class RoleResolver
{
    /// <summary>
    /// Picks the role for a technician who is a member of <paramref name="groups"/> (IDs and display names).
    /// With group lists configured, someone in none of them gets <see cref="AppRole.Reader"/>: least privilege wins.
    /// </summary>
    public static AppRole Resolve(RoleSettings settings, IEnumerable<string> groups)
    {
        if (!settings.UsesGroups)
        {
            return settings.Default;
        }

        var member = groups.ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (settings.AdminGroups.Any(member.Contains))
        {
            return AppRole.Admin;
        }

        return settings.ServiceDeskGroups.Any(member.Contains) ? AppRole.ServiceDesk : AppRole.Reader;
    }
}
