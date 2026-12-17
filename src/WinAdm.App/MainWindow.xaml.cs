using System.Windows;
using WinAdm.Presentation.ViewModels;

namespace WinAdm.App;

public partial class MainWindow : Window
{
    public MainWindow(MainViewModel viewModel)
    {
        InitializeComponent();
        DataContext = viewModel;
    }
}
