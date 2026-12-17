using System.Windows;
using WinAdm.Presentation.ViewModels.Onboarding;

namespace WinAdm.App;

public partial class NewUserWizardWindow : Window
{
    private readonly NewUserWizardViewModel _viewModel;

    public NewUserWizardWindow(NewUserWizardViewModel viewModel)
    {
        InitializeComponent();
        DataContext = _viewModel = viewModel;
        Loaded += async (_, _) => await viewModel.LoadCommand.ExecuteAsync(null);
        viewModel.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(NewUserWizardViewModel.Step) && viewModel.IsEnterDetails)
            {
                Dispatcher.BeginInvoke(() => FirstNameBox.Focus());
            }

            if (e.PropertyName == nameof(NewUserWizardViewModel.InitialPassword))
            {
                PasswordRow.Visibility = string.IsNullOrEmpty(viewModel.InitialPassword) ? Visibility.Collapsed : Visibility.Visible;
            }
        };
    }

    private void CopyPassword_Click(object sender, RoutedEventArgs e)
    {
        if (!string.IsNullOrEmpty(_viewModel.InitialPassword))
        {
            Clipboard.SetText(_viewModel.InitialPassword);
        }
    }

    private void Close_Click(object sender, RoutedEventArgs e) => Close();
}
