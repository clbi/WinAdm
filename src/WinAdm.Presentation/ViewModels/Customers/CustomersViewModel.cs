using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using WinAdm.Core.Abstractions;
using WinAdm.Core.Profiles;

namespace WinAdm.Presentation.ViewModels.Customers;

/// <summary>
/// The "Customers" window: add, edit and remove connection profiles. Each customer is one Entra tenant plus, optionally,
/// its AD forest. Everything is stored on this PC only.
/// </summary>
public sealed partial class CustomersViewModel : ObservableObject
{
    private readonly CustomerSwitcherViewModel switcher;
    private string? _editingId;

    /// <param name="demoCompanies">Demo companies to choose from: key and display name.</param>
    public CustomersViewModel(CustomerSwitcherViewModel switcher, IReadOnlyList<KeyValuePair<string, string>> demoCompanies)
    {
        this.switcher = switcher;
        DemoCompanies = demoCompanies;
        Selected = switcher.Active ?? switcher.Profiles.FirstOrDefault();
    }

    public CustomerSwitcherViewModel Switcher => switcher;

    public IReadOnlyList<ConnectionMode> Modes { get; } = [ConnectionMode.Live, ConnectionMode.Demo];

    public IReadOnlyList<KeyValuePair<string, string>> DemoCompanies { get; }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(RemoveCommand), nameof(OpenCommand))]
    public partial ConnectionProfile? Selected { get; set; }

    // The editor. Fields are loaded from the selected customer, or cleared by New.
    [ObservableProperty]
    public partial string Name { get; set; } = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsLive))]
    public partial ConnectionMode Mode { get; set; } = ConnectionMode.Live;

    public bool IsLive => Mode == ConnectionMode.Live;

    [ObservableProperty]
    public partial string ClientId { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string TenantId { get; set; } = string.Empty;

    [ObservableProperty]
    public partial bool UseBroker { get; set; } = true;

    [ObservableProperty]
    public partial string ForestName { get; set; } = string.Empty;

    [ObservableProperty]
    public partial bool UseLdaps { get; set; }

    [ObservableProperty]
    public partial string LeaversOu { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string? DemoCompany { get; set; }

    [ObservableProperty]
    public partial string EditorTitle { get; private set; } = "New customer";

    [ObservableProperty]
    public partial string? ErrorText { get; private set; }

    partial void OnSelectedChanged(ConnectionProfile? value)
    {
        if (value is not null)
        {
            Load(value);
        }
    }

    private void Load(ConnectionProfile profile)
    {
        _editingId = profile.Id;
        EditorTitle = $"Edit {profile.Name}";
        Name = profile.Name;
        Mode = profile.Mode;
        ClientId = profile.ClientId ?? string.Empty;
        TenantId = profile.TenantId ?? string.Empty;
        UseBroker = profile.UseBroker;
        ForestName = profile.ForestName ?? string.Empty;
        UseLdaps = profile.UseLdaps;
        LeaversOu = profile.LeaversOu ?? string.Empty;
        DemoCompany = profile.DemoCompany ?? DemoCompanies.FirstOrDefault().Key;
        ErrorText = null;
    }

    [RelayCommand]
    private void New()
    {
        Selected = null;
        _editingId = null;
        EditorTitle = "New customer";
        Name = string.Empty;
        Mode = ConnectionMode.Live;
        ClientId = string.Empty;
        TenantId = string.Empty;
        UseBroker = true;
        ForestName = string.Empty;
        UseLdaps = false;
        LeaversOu = string.Empty;
        DemoCompany = DemoCompanies.FirstOrDefault().Key;
        ErrorText = null;
    }

    /// <summary>The profile the editor describes, or null with <see cref="ErrorText"/> set when it is not valid.</summary>
    public ConnectionProfile? BuildProfile()
    {
        var profile = new ConnectionProfile
        {
            Id = _editingId ?? ConnectionProfile.NewId(),
            Name = Name.Trim(),
            Mode = Mode,
            ClientId = IsLive ? Blank(ClientId) : null,
            TenantId = IsLive ? Blank(TenantId) : null,
            UseBroker = UseBroker,
            ForestName = Blank(ForestName),
            UseLdaps = UseLdaps,
            LeaversOu = Blank(LeaversOu),
            DemoCompany = IsLive ? null : DemoCompany,
        };

        var errors = profile.Validate().ToList();
        if (switcher.Profiles.Any(p => p.Id != profile.Id && string.Equals(p.Name, profile.Name, StringComparison.CurrentCultureIgnoreCase)))
        {
            errors.Add($"There is already a customer called {profile.Name}.");
        }

        ErrorText = errors.Count == 0 ? null : string.Join("\n", errors);
        return errors.Count == 0 ? profile : null;
    }

    [RelayCommand]
    private async Task SaveAsync()
    {
        if (BuildProfile() is not { } profile)
        {
            return;
        }

        await switcher.SaveProfileAsync(profile);
        Selected = switcher.Profiles.First(p => p.Id == profile.Id);
    }

    [RelayCommand(CanExecute = nameof(CanRemove))]
    private async Task RemoveAsync()
    {
        if (Selected is { } profile && await switcher.RemoveProfileAsync(profile))
        {
            Selected = switcher.Active ?? switcher.Profiles.FirstOrDefault();
        }
    }

    private bool CanRemove() => Selected is not null && switcher.Profiles.Count > 1;

    [RelayCommand(CanExecute = nameof(CanOpen))]
    private async Task OpenAsync()
    {
        if (Selected is { } profile && !await switcher.SwitchToAsync(profile))
        {
            ErrorText = switcher.ErrorText;
        }
    }

    private bool CanOpen() => Selected is not null;

    private static string? Blank(string value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}
