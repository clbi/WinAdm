using WinAdm.Core.Abstractions;
using WinAdm.Core.Configuration;
using WinAdm.Core.Roles;

namespace WinAdm.Core.Profiles;

/// <summary>
/// One customer an admin works with: an Entra tenant and, optionally, the AD forest that syncs to it.
/// Profiles are kept on this PC only (profiles.json next to settings.json), so a consultant can switch customer
/// from a menu instead of editing settings and restarting.
/// </summary>
public sealed record ConnectionProfile
{
    public required string Id { get; init; }

    /// <summary>What the admin calls the customer, shown in the customer menu.</summary>
    public required string Name { get; init; }

    public ConnectionMode Mode { get; init; } = ConnectionMode.Demo;

    /// <summary>Application (client) ID of the customer's own WinAdm app registration. Live profiles only.</summary>
    public string? ClientId { get; init; }

    /// <summary>Tenant ID or verified domain. Live profiles only.</summary>
    public string? TenantId { get; init; }

    public bool UseBroker { get; init; } = true;

    /// <summary>
    /// The customer's on-premises AD forest or a domain controller in it, such as corp.contoso.com. WinAdm binds to it
    /// when a change touches a synced object. Empty uses the domain of the logged-on Windows user.
    /// </summary>
    public string? ForestName { get; init; }

    /// <summary>Connect to AD over LDAPS (636) instead of signed and sealed LDAP (389).</summary>
    public bool UseLdaps { get; init; }

    /// <summary>OU that offboarding moves this customer's leavers to. Empty skips the step.</summary>
    public string? LeaversOu { get; init; }

    /// <summary>Which made-up company a demo profile shows.</summary>
    public string? DemoCompany { get; init; }

    public static string NewId() => Guid.NewGuid().ToString("N")[..12];

    /// <summary>The settings this customer's workspace is built from. Roles are the same for every customer.</summary>
    public WinAdmSettings ToSettings(RoleSettings? roles = null) => new()
    {
        Mode = Mode,
        Entra = new EntraSettings { ClientId = ClientId, TenantId = string.IsNullOrWhiteSpace(TenantId) ? "organizations" : TenantId.Trim(), UseBroker = UseBroker },
        ActiveDirectory = new ActiveDirectorySettings { Server = ForestName, UseLdaps = UseLdaps, LeaversOu = LeaversOu },
        Roles = roles ?? new RoleSettings(),
        DemoCompany = DemoCompany,
    };

    /// <summary>A profile for the tenant configured in settings.json, so existing installs keep working after upgrading.</summary>
    public static ConnectionProfile FromSettings(string id, string name, WinAdmSettings settings) => new()
    {
        Id = id,
        Name = name,
        Mode = settings.Mode,
        ClientId = settings.Entra.ClientId,
        TenantId = settings.Entra.TenantId,
        UseBroker = settings.Entra.UseBroker,
        ForestName = settings.ActiveDirectory.Server,
        UseLdaps = settings.ActiveDirectory.UseLdaps,
        LeaversOu = settings.ActiveDirectory.LeaversOu,
        DemoCompany = settings.DemoCompany,
    };

    /// <summary>Human-readable problems. Empty when the profile can be connected.</summary>
    public IReadOnlyList<string> Validate()
    {
        var errors = new List<string>();
        if (string.IsNullOrWhiteSpace(Name))
        {
            errors.Add("Give the customer a name.");
        }

        if (Mode == ConnectionMode.Live && string.IsNullOrWhiteSpace(TenantId))
        {
            errors.Add("Entra:TenantId is missing. Use the tenant ID or a verified domain of the customer's tenant.");
        }

        if (!string.IsNullOrWhiteSpace(ForestName) && Uri.CheckHostName(ForestName.Trim()) != UriHostNameType.Dns)
        {
            errors.Add($"AD forest '{ForestName}' must be a DNS name such as corp.contoso.com or dc01.corp.contoso.com.");
        }

        errors.AddRange(ToSettings().Validate());
        return errors;
    }

    public override string ToString() => Name;
}
