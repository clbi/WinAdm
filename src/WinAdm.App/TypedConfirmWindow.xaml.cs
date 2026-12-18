using System.Windows;
using System.Windows.Controls;
using WinAdm.Core.Abstractions;
using WinAdm.Presentation.Dialogs;

namespace WinAdm.App;

/// <summary>Preview for actions that cannot be undone. Run stays disabled until the admin types the expected text.</summary>
public partial class TypedConfirmWindow : Window
{
    private readonly string _mustType;

    public TypedConfirmWindow(string title, IReadOnlyList<PlannedChange> changes, string mustType)
    {
        InitializeComponent();
        _mustType = mustType;
        Title = title;
        Heading.Text = title;
        Prompt.Text = $"Type {mustType} to confirm.";
        Changes.ItemsSource = changes;
        Loaded += (_, _) => Answer.Focus();
    }

    private void OnAnswerChanged(object sender, TextChangedEventArgs e) =>
        RunButton.IsEnabled = string.Equals(Answer.Text.Trim(), _mustType, StringComparison.Ordinal);

    private void OnRun(object sender, RoutedEventArgs e) => DialogResult = true;
}

public sealed class WpfTypedConfirmation : ITypedConfirmation
{
    public Task<bool> ConfirmTypedAsync(string title, IReadOnlyList<PlannedChange> changes, string mustType)
    {
        var window = new TypedConfirmWindow(title, changes, mustType) { Owner = WpfOperationDialogs.ActiveWindow };
        return Task.FromResult(window.ShowDialog() == true);
    }
}
