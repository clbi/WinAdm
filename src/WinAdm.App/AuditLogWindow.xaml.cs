using System.Windows;
using WinAdm.Presentation.ViewModels;

namespace WinAdm.App;

public partial class AuditLogWindow : Window
{
    public AuditLogWindow(AuditLogViewModel viewModel)
    {
        InitializeComponent();
        DataContext = viewModel;

        // Reload whenever the window comes to the front, so changes made in the main window show up.
        Activated += async (_, _) => await viewModel.RefreshAsync();
    }
}
