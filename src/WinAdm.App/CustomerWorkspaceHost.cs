using System.Windows;
using System.Windows.Interop;
using Microsoft.Extensions.DependencyInjection;
using WinAdm.Composition;
using WinAdm.Core.Profiles;
using WinAdm.Presentation.ViewModels.Customers;

namespace WinAdm.App;

/// <summary>
/// Keeps one main window per opened customer. Switching hides the current window and shows the other one in the same
/// place, so each customer keeps its sign-in, search and selected user.
/// </summary>
public sealed class CustomerWorkspaceHost(CustomerWorkspaces workspaces, Action onLastWindowClosed) : ICustomerWorkspaceHost
{
    private readonly Dictionary<string, MainWindow> _windows = [];
    private readonly Dictionary<Window, List<Window>> _hiddenChildren = [];
    private MainWindow? _active;
    private bool _closingFromHost;

    /// <summary>Handle of the window in front, used as the parent of sign-in prompts.</summary>
    public IntPtr ActiveHandle => _active is null ? IntPtr.Zero : new WindowInteropHelper(_active).Handle;

    public Task ActivateAsync(ConnectionProfile profile)
    {
        var services = workspaces.Get(profile, out var created);
        if (created || !_windows.TryGetValue(profile.Id, out var window))
        {
            CloseWindow(profile.Id);
            window = services.GetRequiredService<MainWindow>();
            window.Title = $"WinAdm · {profile.Name}";
            window.Closed += (_, _) =>
            {
                if (!_closingFromHost && window == _active)
                {
                    onLastWindowClosed();
                }
            };
            _windows[profile.Id] = window;
        }

        if (window == _active)
        {
            window.Activate();
            return Task.CompletedTask;
        }

        if (_active is { } previous)
        {
            window.WindowStartupLocation = WindowStartupLocation.Manual;
            window.WindowState = WindowState.Normal;
            var bounds = previous.RestoreBounds.IsEmpty ? new Rect(previous.Left, previous.Top, previous.Width, previous.Height) : previous.RestoreBounds;
            (window.Left, window.Top, window.Width, window.Height) = (bounds.Left, bounds.Top, bounds.Width, bounds.Height);
            window.WindowState = previous.WindowState == WindowState.Minimized ? WindowState.Normal : previous.WindowState;
        }

        window.Show();
        foreach (var child in _hiddenChildren.Remove(window, out var children) ? children : [])
        {
            child.Show();
        }

        window.Activate();
        if (_active is { } old)
        {
            // Owned windows (change log, templates) belong to that customer, so they go away with it and come back later.
            var visible = old.OwnedWindows.Cast<Window>().Where(w => w.IsVisible).ToList();
            visible.ForEach(w => w.Hide());
            _hiddenChildren[old] = visible;
            old.Hide();
        }

        _active = window;
        Application.Current.MainWindow = window;
        return Task.CompletedTask;
    }

    public void Close(string profileId)
    {
        CloseWindow(profileId);
        workspaces.Close(profileId);
    }

    private void CloseWindow(string profileId)
    {
        if (!_windows.Remove(profileId, out var window))
        {
            return;
        }

        _closingFromHost = true;
        try
        {
            _hiddenChildren.Remove(window);
            window.Close();
        }
        finally
        {
            _closingFromHost = false;
        }

        if (window == _active)
        {
            _active = null;
        }
    }
}
