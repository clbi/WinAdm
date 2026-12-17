using System.Windows;
using WinAdm.Presentation.ViewModels;

namespace WinAdm.App;

public partial class MainWindow : Window
{
    private readonly MainViewModel _viewModel;
    private readonly OffboardingViewModelFactory _offboarding;
    private readonly Func<AuditLogWindow> _createChangeLog;
    private AuditLogWindow? _changeLog;

    public MainWindow(MainViewModel viewModel, OffboardingViewModelFactory offboarding, Func<AuditLogWindow> createChangeLog)
    {
        InitializeComponent();
        _viewModel = viewModel;
        _offboarding = offboarding;
        DataContext = viewModel;
        _createChangeLog = createChangeLog;
    }

    private void OpenChangeLog_Click(object sender, RoutedEventArgs e)
    {
        if (_changeLog is null)
        {
            _changeLog = _createChangeLog();
            _changeLog.Owner = this;
            _changeLog.Closed += (_, _) => _changeLog = null;
            _changeLog.Show();
        }
        else
        {
            _changeLog.Activate();
        }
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
