using WinAdm.Core.Abstractions;
using WinAdm.Core.Roles;

namespace WinAdm.Core.Configuration;

/// <summary>
/// User-editable settings. Read from appsettings.json next to the exe, then %APPDATA%\WinAdm\settings.json,
/// then environment variables prefixed WINADM_ (for example WINADM_Mode=Live, WINADM_Entra__ClientId=...).
/// </summary>
public sealed class WinAdmSettings
{
    /// <summary>Demo (built-in data, the default) or Live (a real tenant).</summary>
    public ConnectionMode Mode { get; set; } = ConnectionMode.Demo;

    public EntraSettings Entra { get; set; } = new();

    /// <summary>Which buttons each technician sees (Admin, ServiceDesk, Reader), optionally by group membership.</summary>
    public RoleSettings Roles { get; set; } = new();

    /// <summary>Returns human-readable problems. Empty when the settings can be used as they are.</summary>
    public IReadOnlyList<string> Validate()
    {
        if (Mode != ConnectionMode.Live)
        {
            return [];
        }

        var errors = new List<string>();
        if (string.IsNullOrWhiteSpace(Entra.ClientId))
        {
            errors.Add("Entra:ClientId is missing. Register WinAdm in your tenant and paste the Application (client) ID.");
        }
        else if (!Guid.TryParse(Entra.ClientId, out _))
        {
            errors.Add($"Entra:ClientId '{Entra.ClientId}' is not a GUID.");
        }

        if (!EntraSettings.IsValidTenant(Entra.TenantId))
        {
            errors.Add($"Entra:TenantId '{Entra.TenantId}' must be a tenant ID (GUID), a verified domain such as contoso.com, or 'organizations'.");
        }

        return errors;
    }
}

public sealed class EntraSettings
{
    /// <summary>
    /// Application (client) ID of the app registration. WinAdm is free and ships without one:
    /// each organization registers its own public client app and puts the ID here.
    /// </summary>
    public string? ClientId { get; set; }

    /// <summary>Tenant ID or verified domain. 'organizations' lets any work account sign in (multi-tenant registrations).</summary>
    public string TenantId { get; set; } = "organizations";

    /// <summary>Use the Windows account broker (WAM) for sign-in. Falls back to the system browser when false.</summary>
    public bool UseBroker { get; set; } = true;

    internal static bool IsValidTenant(string? tenant)
    {
        if (string.IsNullOrWhiteSpace(tenant))
        {
            return false;
        }

        if (tenant.Equals("organizations", StringComparison.OrdinalIgnoreCase) || Guid.TryParse(tenant, out _))
        {
            return true;
        }

        // 'common' and 'consumers' would allow personal Microsoft accounts, which cannot administer a directory.
        return tenant.Contains('.') && Uri.CheckHostName(tenant) == UriHostNameType.Dns;
    }
}
