using CommunityToolkit.Mvvm.ComponentModel;
using WinAdm.Core.Abstractions;
using WinAdm.Core.Model;
using WinAdm.Core.Roles;

namespace WinAdm.Presentation.ViewModels;

/// <summary>
/// The signed-in technician's role in WinAdm and what it lets them do. Shared by the main window and the quick actions.
/// The role hides buttons; Entra and AD still decide what really succeeds.
/// </summary>
public sealed partial class AccessViewModel : ObservableObject
{
    private readonly RoleSettings settings;

    /// <param name="canSwitchRole">True in demo mode, so anyone can try how each role looks. Never in live mode.</param>
    public AccessViewModel(RoleSettings? settings = null, bool canSwitchRole = false)
    {
        this.settings = settings ?? new RoleSettings();
        CanSwitchRole = canSwitchRole;
        Role = this.settings.Default;
    }

    /// <summary>Everyone can do everything. For tests and callers that do not care about roles.</summary>
    public static AccessViewModel FullAccess() => new(new RoleSettings { Default = AppRole.Admin });

    public bool CanSwitchRole { get; }

    /// <summary>The roles offered by the demo role picker.</summary>
    public IReadOnlyList<RoleOption> RoleOptions { get; } =
        [.. new[] { AppRole.Admin, AppRole.ServiceDesk, AppRole.Reader }.Select(r => new RoleOption(r, RolePolicy.DisplayName(r)))];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(RoleName), nameof(SelectedRoleOption))]
    public partial AppRole Role { get; set; }

    /// <summary>Two-way binding for the role picker. Ignored unless <see cref="CanSwitchRole"/>.</summary>
    public RoleOption SelectedRoleOption
    {
        get => RoleOptions.First(o => o.Role == Role);
        set
        {
            if (CanSwitchRole && value is not null)
            {
                Role = value.Role;
            }
        }
    }

    public string RoleName => RolePolicy.DisplayName(Role);

    /// <summary>Raised after the role changed, so views can re-evaluate buttons and commands.</summary>
    public event EventHandler? Changed;

    partial void OnRoleChanged(AppRole value) => Changed?.Invoke(this, EventArgs.Empty);

    public bool Can(AppPermission permission) => RolePolicy.Allows(Role, permission);

    /// <summary>
    /// Sets the role after sign-in from the technician's group memberships. Without group lists in the settings,
    /// the configured default applies and nothing is looked up.
    /// </summary>
    public async Task ApplySignInAsync(Session session, IReadOnlyList<DirectoryObject> objects, IDirectoryProvider directory, CancellationToken cancellationToken = default)
    {
        if (!settings.UsesGroups)
        {
            Role = settings.Default;
            return;
        }

        var me = objects.OfType<UserSummary>().FirstOrDefault(u => string.Equals(u.UserPrincipalName, session.AdminUpn, StringComparison.OrdinalIgnoreCase));
        var details = me is null ? null : await directory.GetUserDetailsAsync(me.Id, cancellationToken);
        var groups = details?.Groups.SelectMany(g => new[] { g.Id, g.DisplayName }) ?? [];
        Role = RoleResolver.Resolve(settings, groups);
    }
}

public sealed record RoleOption(AppRole Role, string Name)
{
    public override string ToString() => Name;
}
