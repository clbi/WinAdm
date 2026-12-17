using System.Windows;
using WinAdm.Presentation.ViewModels;

namespace WinAdm.App;

public partial class MainWindow : Window
{
    private readonly MainViewModel _viewModel;
    private readonly OffboardingViewModelFactory _offboarding;

    public MainWindow(MainViewModel viewModel, OffboardingViewModelFactory offboarding)
    {
        InitializeComponent();
        _viewModel = viewModel;
        _offboarding = offboarding;
        DataContext = viewModel;
    }

    private void Offboard_Click(object sender, RoutedEventArgs e)
    {
        if (_viewModel.SelectedUser is not { } card || _viewModel.Session is not { } session)
        {
            return;
        }

        var wizard = _offboarding.Create(card.Details, session);
        wizard.Completed += (_, _) => _ = _viewModel.ReloadSelectedUserAsync();
        new OffboardingWindow(wizard) { Owner = this }.ShowDialog();
    }
}
