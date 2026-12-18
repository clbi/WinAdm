using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using WinAdm.Core.Abstractions;
using WinAdm.Core.Model;
using WinAdm.Core.Roles;
using WinAdm.Core.Search;

namespace WinAdm.Presentation.ViewModels;

/// <summary>The main window: sign in, load the directory, quick search, show the selected user and act on them.</summary>
public sealed partial class MainViewModel : ObservableObject
{
    private readonly IAuthenticator authenticator;
    private readonly IDirectoryProvider directory;
    private SearchIndex _index = new([]);
    private CancellationTokenSource? _detailsCts;

    public MainViewModel(IAuthenticator authenticator, IDirectoryProvider directory, QuickActionsViewModel? quickActions = null, AccessViewModel? access = null)
    {
        this.authenticator = authenticator;
        this.directory = directory;
        QuickActions = quickActions;
        Access = quickActions?.Access ?? access ?? AccessViewModel.FullAccess();
        Access.Changed += (_, _) =>
        {
            OnPropertyChanged(nameof(CanCreateUsers));
            OnPropertyChanged(nameof(CanOffboard));
            OnPropertyChanged(nameof(CanEditTemplates));
            OnPropertyChanged(nameof(CanManageScripts));
            OnPropertyChanged(nameof(CanSchedule));
        };
        if (quickActions is not null)
        {
            quickActions.Changed = OnUserChangedAsync;
        }
    }

    /// <summary>Actions for the selected user. Null when the app runs read-only.</summary>
    public QuickActionsViewModel? QuickActions { get; }

    /// <summary>True when the directory can be changed. Write buttons (quick actions, new user, offboarding) are hidden otherwise.</summary>
    public bool CanWrite => QuickActions is not null;

    /// <summary>The technician's role in WinAdm, which decides the buttons below.</summary>
    public AccessViewModel Access { get; }

    public bool CanCreateUsers => CanWrite && Access.Can(AppPermission.CreateUser);

    public bool CanOffboard => CanWrite && Access.Can(AppPermission.Offboard);

    public bool CanEditTemplates => Access.Can(AppPermission.EditTemplates);

    public bool CanManageScripts => Access.Can(AppPermission.ManageScripts);

    /// <summary>Scheduling buttons are shown, and due actions run, only when this is true.</summary>
    public bool CanSchedule => CanWrite && Access.Can(AppPermission.ScheduleActions);

    public string SignInLabel => authenticator.Mode == ConnectionMode.Demo ? "Sign in (demo)" : "Sign in";

    public ObservableCollection<SearchResultViewModel> Results { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsSignedIn), nameof(ConnectionText))]
    public partial Session? Session { get; private set; }

    [ObservableProperty]
    public partial bool IsBusy { get; private set; }

    [ObservableProperty]
    public partial string StatusText { get; private set; } = "Not signed in";

    [ObservableProperty]
    public partial string Query { get; set; } = string.Empty;

    [ObservableProperty]
    public partial SearchResultViewModel? SelectedResult { get; set; }

    [ObservableProperty]
    public partial UserCardViewModel? SelectedUser { get; private set; }

    public bool IsSignedIn => Session is not null;

    public string ConnectionText => Session is null
        ? "Not connected"
        : $"{Session.TenantName}{(Session.ForestName is null ? "" : $" · {Session.ForestName}")} · {Session.AdminUpn}";

    [RelayCommand]
    private async Task SignInAsync(CancellationToken cancellationToken)
    {
        IsBusy = true;
        try
        {
            StatusText = "Signing in…";
            Session = await authenticator.SignInAsync(cancellationToken);
            StatusText = "Loading directory…";
            var objects = await directory.LoadAllAsync(cancellationToken);
            await Access.ApplySignInAsync(Session!, objects, directory, cancellationToken);
            _index = new SearchIndex(objects);
            QuickActions?.SetGroups(objects.OfType<GroupSummary>());
            StatusText = $"Signed in as {Access.RoleName} · {objects.OfType<UserSummary>().Count()} users, {objects.OfType<GroupSummary>().Count()} groups, {objects.OfType<DeviceSummary>().Count()} devices loaded";
            RunSearch();
        }
        catch (OperationCanceledException)
        {
            StatusText = "Cancelled";
        }
        catch (Exception ex)
        {
            Session = null;
            StatusText = $"Sign-in failed: {ex.Message}";
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    private async Task SignOutAsync()
    {
        await authenticator.SignOutAsync();
        Session = null;
        _index = new SearchIndex([]);
        Results.Clear();
        SelectedUser = null;
        QuickActions?.Attach(null, null);
        StatusText = "Not signed in";
    }

    partial void OnQueryChanged(string value) => RunSearch();

    partial void OnSelectedResultChanged(SearchResultViewModel? value) => _ = LoadSelectedAsync(value);

    private void RunSearch()
    {
        Results.Clear();
        foreach (var hit in _index.Search(Query))
        {
            Results.Add(new SearchResultViewModel(hit.Object));
        }
    }

    /// <summary>Reloads the user card after something changed the selected user, such as offboarding.</summary>
    public Task ReloadSelectedUserAsync() => LoadSelectedAsync(SelectedResult);

    /// <summary>Loads the user card. Exposed so tests can await it.</summary>
    internal Task? PendingDetails { get; private set; }

    private Task LoadSelectedAsync(SearchResultViewModel? result)
    {
        _detailsCts?.Cancel();
        _detailsCts = new CancellationTokenSource();
        PendingDetails = LoadUserAsync(result?.Object as UserSummary, _detailsCts.Token);
        return PendingDetails;
    }

    private async Task LoadUserAsync(UserSummary? user, CancellationToken cancellationToken)
    {
        if (user is null)
        {
            SelectedUser = null;
            QuickActions?.Attach(Session, null);
            return;
        }

        try
        {
            var details = await directory.GetUserDetailsAsync(user.Id, cancellationToken);
            if (!cancellationToken.IsCancellationRequested)
            {
                SelectedUser = details is null ? null : new UserCardViewModel(details, TimeProvider.System);
                QuickActions?.Attach(Session, details);
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            StatusText = $"Could not load {user.DisplayName}: {ex.Message}";
        }
    }

    /// <summary>After a quick action: rebuild the index so lists show the new state, then reload the card.</summary>
    private async Task OnUserChangedAsync(string userId)
    {
        var objects = await directory.LoadAllAsync();
        _index = new SearchIndex(objects);
        QuickActions?.SetGroups(objects.OfType<GroupSummary>());
        var selectedId = SelectedResult?.Object.Id;
        RunSearch();
        var reselected = Results.FirstOrDefault(r => r.Object.Id == selectedId);
        if (reselected is not null)
        {
            SelectedResult = reselected;
            await PendingDetails!;
        }
        else
        {
            await LoadUserAsync(objects.OfType<UserSummary>().FirstOrDefault(u => u.Id == userId), CancellationToken.None);
        }
    }

    /// <summary>Reloads the directory after a change made elsewhere (such as the new-user wizard) and shows <paramref name="userId"/> if given.</summary>
    public async Task ReloadDirectoryAsync(string? userId = null, CancellationToken cancellationToken = default)
    {
        if (Session is null)
        {
            return;
        }

        var objects = await directory.LoadAllAsync(cancellationToken);
        _index = new SearchIndex(objects);
        QuickActions?.SetGroups(objects.OfType<GroupSummary>());
        if (userId is not null && objects.OfType<UserSummary>().FirstOrDefault(u => u.Id == userId) is { } user)
        {
            Query = user.UserPrincipalName;
            SelectedResult = Results.FirstOrDefault(r => r.Object.Id == userId);
        }
        else
        {
            RunSearch();
        }
    }
}
