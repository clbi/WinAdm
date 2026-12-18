using System.Globalization;
using System.IO;
using System.Text;
using System.Windows;
using Microsoft.Win32;
using WinAdm.Core.Onboarding.HrImport;
using WinAdm.Presentation.ViewModels.HrImport;

namespace WinAdm.App;

public partial class HrImportWindow : Window
{
    private readonly HrImportViewModel _viewModel;

    public HrImportWindow(HrImportViewModel viewModel)
    {
        InitializeComponent();
        DataContext = _viewModel = viewModel;
        Loaded += async (_, _) => await viewModel.LoadCommand.ExecuteAsync(null);
    }

    private void OpenFile_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Title = "Open HR file",
            Filter = "HR files (*.csv;*.xlsx;*.txt)|*.csv;*.xlsx;*.txt|All files (*.*)|*.*",
        };
        if (dialog.ShowDialog(this) == true)
        {
            _viewModel.OpenFile(dialog.FileName);
        }
    }

    private void SaveSample_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new SaveFileDialog { Title = "Save sample HR file", FileName = "winadm-hr-import.csv", Filter = "CSV (*.csv)|*.csv" };
        if (dialog.ShowDialog(this) == true)
        {
            File.WriteAllText(dialog.FileName, HrImportPlanner.SampleCsv(CultureInfo.CurrentCulture.TextInfo.ListSeparator), new UTF8Encoding(true));
        }
    }

    private async void Create_Click(object sender, RoutedEventArgs e)
    {
        if (!_viewModel.CreateCommand.CanExecute(null))
        {
            return;
        }

        var answer = MessageBox.Show(this,
            $"Create {_viewModel.IncludedCount} accounts with their groups, licenses and mailbox settings? Each one is recorded in the change log.",
            "HR import", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No);
        if (answer == MessageBoxResult.Yes)
        {
            await _viewModel.CreateCommand.ExecuteAsync(null);
        }
    }

    private void SaveResults_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new SaveFileDialog
        {
            Title = "Save HR import results",
            FileName = $"winadm-hr-import-{DateTime.Now:yyyyMMdd-HHmm}.csv",
            Filter = "CSV (*.csv)|*.csv",
        };
        if (dialog.ShowDialog(this) == true)
        {
            File.WriteAllText(dialog.FileName, _viewModel.ResultsCsv(), new UTF8Encoding(true));
            MessageBox.Show(this, "The file holds initial passwords. Hand it over securely and delete it afterwards.",
                "HR import", MessageBoxButton.OK, MessageBoxImage.Information);
        }
    }

    private void Close_Click(object sender, RoutedEventArgs e) => Close();
}
