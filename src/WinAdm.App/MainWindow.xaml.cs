using System.Windows;
using WinAdm.Presentation.ViewModels;

namespace WinAdm.App;

public partial class MainWindow : Window
{
    private readonly Func<AuditLogWindow> _createChangeLog;
    private AuditLogWindow? _changeLog;

    public MainWindow(MainViewModel viewModel, Func<AuditLogWindow> createChangeLog)
    {
        InitializeComponent();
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
}
