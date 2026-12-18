using System.IO;
using System.Windows;
using Microsoft.Win32;
using WinAdm.Presentation.ViewModels.Reports;

namespace WinAdm.App;

public partial class SecurityOverviewWindow : Window
{
    private readonly SecurityOverviewViewModel _viewModel;

    public SecurityOverviewWindow(SecurityOverviewViewModel viewModel)
    {
        InitializeComponent();
        DataContext = _viewModel = viewModel;
        Loaded += async (_, _) => await viewModel.RefreshAsync();
    }

    private void Export_Click(object sender, RoutedEventArgs e) =>
        ReportExport.SaveCsv(this, "security-overview", _viewModel.ExportCsv());
}

/// <summary>Asks where to save a report and writes it as UTF-8 with BOM, so Excel shows å, ä and ö correctly.</summary>
internal static class ReportExport
{
    public static void SaveCsv(Window owner, string baseName, string csv)
    {
        var dialog = new SaveFileDialog
        {
            FileName = $"{baseName}-{DateTime.Now:yyyy-MM-dd}.csv",
            Filter = "CSV file (*.csv)|*.csv",
            AddExtension = true,
        };
        if (dialog.ShowDialog(owner) == true)
        {
            File.WriteAllText(dialog.FileName, csv, new System.Text.UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
        }
    }
}
