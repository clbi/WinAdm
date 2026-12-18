using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using WinAdm.Core.Profiles;

namespace WinAdm.Presentation.ViewModels.Customers;

/// <summary>
/// The customer menu in the top bar. Picking a customer opens its workspace; one that was opened before is still
/// signed in, so switching back and forth needs no new sign-in. Shared by every customer's main window.
/// </summary>
public sealed partial class CustomerSwitcherViewModel(IProfileStore store, ICustomerWorkspaceHost host) : ObservableObject
{
    private bool _switching;

    public ObservableCollection<ConnectionProfile> Profiles { get; } = [];

    /// <summary>The customer whose workspace is showing.</summary>
    [ObservableProperty]
    public partial ConnectionProfile? Active { get; private set; }

    /// <summary>Bound to the menu. Setting it switches customer, or snaps back to <see cref="Active"/> if that fails.</summary>
    public ConnectionProfile? SelectedProfile
    {
        get => Active;
        set
        {
            if (value is not null && value != Active && !_switching)
            {
                _ = SwitchToAsync(value);
            }
        }
    }

    [ObservableProperty]
    public partial string? ErrorText { get; private set; }

    /// <summary>Loads the customer list, seeding it with <paramref name="seed"/> the first time, and opens the customer used last.</summary>
    public async Task InitializeAsync(Func<ProfileList> seed, CancellationToken cancellationToken = default)
    {
        var list = await store.LoadAsync(cancellationToken);
        if (list.Profiles.Count == 0)
        {
            list = seed();
            await store.SaveAsync(list, cancellationToken);
        }

        Profiles.Clear();
        foreach (var profile in list.Profiles)
        {
            Profiles.Add(profile);
        }

        if (list.LastUsed is { } last && !await SwitchToAsync(last))
        {
            // The last customer cannot be opened (for example an edited profiles.json). Fall back to any that can.
            foreach (var other in Profiles.Where(p => p != last).ToList())
            {
                if (await SwitchToAsync(other))
                {
                    break;
                }
            }
        }
    }

    /// <summary>Opens <paramref name="profile"/>. Returns false and sets <see cref="ErrorText"/> if it cannot be opened.</summary>
    public async Task<bool> SwitchToAsync(ConnectionProfile profile)
    {
        _switching = true;
        try
        {
            await host.ActivateAsync(profile);
            Active = profile;
            ErrorText = null;
        }
        catch (Exception ex)
        {
            ErrorText = ex.Message;
            return false;
        }
        finally
        {
            _switching = false;
            OnPropertyChanged(nameof(SelectedProfile));
        }

        await SaveAsync();
        return true;
    }

    /// <summary>Adds a customer, or replaces the one with the same id. An edited customer that is open is reopened with the new settings.</summary>
    public async Task SaveProfileAsync(ConnectionProfile profile)
    {
        var index = Profiles.ToList().FindIndex(p => p.Id == profile.Id);
        if (index < 0)
        {
            Profiles.Add(profile);
        }
        else if (Profiles[index] != profile)
        {
            Profiles[index] = profile;
            host.Close(profile.Id);
            if (Active?.Id == profile.Id)
            {
                Active = null;
                await SwitchToAsync(profile);
                return;
            }
        }

        await SaveAsync();
    }

    /// <summary>Removes a customer. The last one cannot be removed. Removing the open customer switches to the first other one.</summary>
    public async Task<bool> RemoveProfileAsync(ConnectionProfile profile)
    {
        if (Profiles.Count <= 1 || !Profiles.Remove(profile))
        {
            return false;
        }

        if (Active?.Id == profile.Id)
        {
            Active = null;
            foreach (var other in Profiles.ToList())
            {
                if (await SwitchToAsync(other))
                {
                    break;
                }
            }
        }

        host.Close(profile.Id);
        await SaveAsync();
        return true;
    }

    private Task SaveAsync() => store.SaveAsync(new ProfileList([.. Profiles], Active?.Id));
}
