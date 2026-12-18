using System.Windows;
using WinAdm.Presentation.ViewModels.Automation;

namespace WinAdm.App;

public partial class ScriptsWindow : Window
{
    public ScriptsWindow(ScriptsViewModel viewModel)
    {
        InitializeComponent();
        DataContext = viewModel;
        Loaded += async (_, _) => await viewModel.LoadCommand.ExecuteAsync(null);
    }
}
