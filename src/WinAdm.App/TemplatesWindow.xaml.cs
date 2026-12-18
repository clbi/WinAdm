using System.Windows;
using Microsoft.Win32;
using WinAdm.Core.Onboarding;
using WinAdm.Presentation.ViewModels.Onboarding;

namespace WinAdm.App;

public partial class TemplatesWindow : Window
{
    private readonly TemplatesViewModel _viewModel;

    public TemplatesWindow(TemplatesViewModel viewModel)
    {
        InitializeComponent();
        DataContext = _viewModel = viewModel;
        Loaded += async (_, _) => await viewModel.LoadCommand.ExecuteAsync(null);
    }

    private async void Delete_Click(object sender, RoutedEventArgs e)
    {
        if (_viewModel.Editor is not { } editor || !_viewModel.DeleteCommand.CanExecute(null))
        {
            return;
        }

        var answer = MessageBox.Show(this, $"Delete the template \"{editor.Name}\"? Users already created from it are not affected.",
            "Delete template", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No);
        if (answer == MessageBoxResult.Yes)
        {
            await _viewModel.DeleteCommand.ExecuteAsync(null);
        }
    }

    private async void Export_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new SaveFileDialog
        {
            Title = "Export templates",
            FileName = "winadm-templates.json",
            Filter = "WinAdm templates (*.json)|*.json",
        };
        if (dialog.ShowDialog(this) == true)
        {
            await _viewModel.ExportAsync(dialog.FileName);
        }
    }

    private async void Import_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog { Title = "Import templates", Filter = "WinAdm templates (*.json)|*.json|All files (*.*)|*.*" };
        if (dialog.ShowDialog(this) != true)
        {
            return;
        }

        var preview = await _viewModel.PreviewImportAsync(dialog.FileName);
        if (preview.FileErrors.Count > 0 || preview.ChangeCount == 0)
        {
            MessageBox.Show(this, preview.Summary + DescribeItems(preview), "Import templates", MessageBoxButton.OK,
                preview.FileErrors.Count > 0 ? MessageBoxImage.Warning : MessageBoxImage.Information);
            return;
        }

        var answer = MessageBox.Show(this,
            preview.Summary + DescribeItems(preview) + "\n\nImport now? Unsaved edits in this window are discarded.",
            "Import templates", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No);
        if (answer == MessageBoxResult.Yes)
        {
            await _viewModel.ApplyImportAsync(preview);
        }
    }

    private static string DescribeItems(TemplateImportPreview preview) =>
        string.Concat(preview.Items.Select(i =>
            $"\n\n• {i.Template.Name}: " + i.Action switch
            {
                TemplateImportAction.Add => "new",
                TemplateImportAction.Replace => i.ReplacesName == i.Template.Name ? "updated" : $"replaces \"{i.ReplacesName}\"",
                TemplateImportAction.Unchanged => "unchanged",
                _ => "skipped",
            }
            + string.Concat(i.Errors.Concat(i.Warnings).Select(m => "\n   " + m))));
}
