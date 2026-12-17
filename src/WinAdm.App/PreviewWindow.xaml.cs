using System.Windows;
using WinAdm.Core.Abstractions;

namespace WinAdm.App;

/// <summary>Shows the planned changes of an operation and asks the admin to run or cancel.</summary>
public partial class PreviewWindow : Window
{
    public PreviewWindow(string title, IReadOnlyList<PlannedChange> changes)
    {
        InitializeComponent();
        Title = title;
        Heading.Text = title;
        Changes.ItemsSource = changes;
    }

    private void OnRun(object sender, RoutedEventArgs e) => DialogResult = true;
}
