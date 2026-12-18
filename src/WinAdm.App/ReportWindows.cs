using System.Windows;
using Microsoft.Extensions.DependencyInjection;

namespace WinAdm.App;

/// <summary>Opens the read-only report windows (security overview, license optimization), one of each at a time.</summary>
public sealed class ReportWindows(IServiceProvider services)
{
    private readonly Dictionary<Type, Window> _open = [];

    public void Show<TWindow>(Window owner)
        where TWindow : Window
    {
        if (_open.TryGetValue(typeof(TWindow), out var existing))
        {
            existing.Activate();
            return;
        }

        var window = services.GetRequiredService<TWindow>();
        window.Owner = owner;
        window.Closed += (_, _) => _open.Remove(typeof(TWindow));
        _open[typeof(TWindow)] = window;
        window.Show();
    }
}
