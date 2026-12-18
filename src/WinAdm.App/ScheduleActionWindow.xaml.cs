using System.Windows;
using WinAdm.Presentation.ViewModels.Automation;

namespace WinAdm.App;

public partial class ScheduleActionWindow : Window
{
    public ScheduleActionWindow(ScheduleActionViewModel viewModel)
    {
        InitializeComponent();
        DataContext = viewModel;
    }

    private void Close_Click(object sender, RoutedEventArgs e) => Close();
}
