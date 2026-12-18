namespace WinAdm.Core.Roles;

/// <summary>
/// What a technician may do in WinAdm. The role only decides which buttons the app shows;
/// Entra roles and AD permissions are what actually protect the directory.
/// </summary>
public enum AppRole
{
    /// <summary>Search and look. No changes.</summary>
    Reader,

    /// <summary>First-line support: reset passwords, unlock accounts, sign users out.</summary>
    ServiceDesk,

    /// <summary>Everything WinAdm can do.</summary>
    Admin,
}

/// <summary>One thing the app can do that a role may or may not allow.</summary>
public enum AppPermission
{
    ResetPassword,
    UnlockAccount,
    RevokeSessions,
    EnableDisableAccount,
    ManageGroupMembership,
    CreateUser,
    Offboard,
    EditTemplates,
    ManageScripts,
    ScheduleActions,
    SyncDevice,
    LockDevice,
    RetireOrWipeDevice,
    ViewBitLockerKey,
    ViewLapsPassword,
}

public static class RolePolicy
{
    private static readonly IReadOnlySet<AppPermission> ServiceDesk = new HashSet<AppPermission>
    {
        AppPermission.ResetPassword,
        AppPermission.UnlockAccount,
        AppPermission.RevokeSessions,
        AppPermission.SyncDevice,
        AppPermission.LockDevice,
        AppPermission.ViewBitLockerKey,
    };

    public static bool Allows(AppRole role, AppPermission permission) => role switch
    {
        AppRole.Admin => true,
        AppRole.ServiceDesk => ServiceDesk.Contains(permission),
        _ => false,
    };

    public static IReadOnlyList<AppPermission> PermissionsOf(AppRole role) =>
        Enum.GetValues<AppPermission>().Where(p => Allows(role, p)).ToList();

    public static string DisplayName(AppRole role) => role switch
    {
        AppRole.ServiceDesk => "Service desk",
        _ => role.ToString(),
    };
}
