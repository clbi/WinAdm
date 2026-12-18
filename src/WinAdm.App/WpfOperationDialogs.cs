using System.Windows;
using WinAdm.Core.Abstractions;
using WinAdm.Presentation.Dialogs;

namespace WinAdm.App;

public sealed class WpfOperationDialogs : IOperationDialogs
{
    /// <summary>The window the admin is working in, so dialogs open on top of child windows such as Devices.</summary>
    internal static Window ActiveWindow =>
        Application.Current.Windows.OfType<Window>().FirstOrDefault(w => w.IsActive) ?? Application.Current.MainWindow;

    public Task<bool> ConfirmAsync(string title, IReadOnlyList<PlannedChange> changes)
    {
        var window = new PreviewWindow(title, changes) { Owner = ActiveWindow };
        return Task.FromResult(window.ShowDialog() == true);
    }

    public Task ShowResultAsync(string title, string message, bool succeeded, string? secret = null)
    {
        new ResultWindow(title, message, succeeded, secret) { Owner = ActiveWindow }.ShowDialog();
        return Task.CompletedTask;
    }
}
