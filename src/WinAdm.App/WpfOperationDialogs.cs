using System.Windows;
using WinAdm.Core.Abstractions;
using WinAdm.Presentation.Dialogs;

namespace WinAdm.App;

public sealed class WpfOperationDialogs : IOperationDialogs
{
    public Task<bool> ConfirmAsync(string title, IReadOnlyList<PlannedChange> changes)
    {
        var window = new PreviewWindow(title, changes) { Owner = Application.Current.MainWindow };
        return Task.FromResult(window.ShowDialog() == true);
    }

    public Task ShowResultAsync(string title, string message, bool succeeded, string? secret = null)
    {
        new ResultWindow(title, message, succeeded, secret) { Owner = Application.Current.MainWindow }.ShowDialog();
        return Task.CompletedTask;
    }
}
