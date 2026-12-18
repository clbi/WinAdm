using System.Windows;
using WinAdm.Presentation.ViewModels.Reports;

namespace WinAdm.App;

public partial class LicenseOptimizationWindow : Window
{
    private readonly LicenseOptimizationViewModel _viewModel;

    public LicenseOptimizationWindow(LicenseOptimizationViewModel viewModel)
    {
        InitializeComponent();
        DataContext = _viewModel = viewModel;
        Loaded += async (_, _) => await viewModel.RefreshAsync();
    }

    private void Export_Click(object sender, RoutedEventArgs e) =>
        ReportExport.SaveCsv(this, "license-optimization", _viewModel.ExportCsv());
}
