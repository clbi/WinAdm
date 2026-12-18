using System.Windows;
using WinAdm.Presentation.ViewModels.Automation;

namespace WinAdm.App;

public partial class ScheduledActionsWindow : Window
{
    public ScheduledActionsWindow(ScheduledActionsViewModel viewModel)
    {
        InitializeComponent();
        DataContext = viewModel;

        // Reload whenever the window comes to the front, so actions that ran or were added elsewhere show up.
        Activated += async (_, _) => await viewModel.LoadAsync();
    }
}
