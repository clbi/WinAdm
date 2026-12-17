using System.ComponentModel;
using System.Windows;
using WinAdm.Presentation.ViewModels;

namespace WinAdm.App;

public partial class OffboardingWindow : Window
{
    private readonly OffboardingViewModel _viewModel;

    public OffboardingWindow(OffboardingViewModel viewModel)
    {
        InitializeComponent();
        _viewModel = viewModel;
        DataContext = viewModel;
    }

    private void Close_Click(object sender, RoutedEventArgs e) => Close();

    /// <summary>Half-finished offboarding is worse than none, so the window stays open while steps run.</summary>
    protected override void OnClosing(CancelEventArgs e)
    {
        if (_viewModel.Stage == OffboardingStage.Running)
        {
            e.Cancel = true;
        }

        base.OnClosing(e);
    }
}
