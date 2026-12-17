using System.Windows;
using WinAdm.Presentation.ViewModels.Onboarding;

namespace WinAdm.App;

public partial class TemplatesWindow : Window
{
    private readonly TemplatesViewModel _viewModel;

    public TemplatesWindow(TemplatesViewModel viewModel)
    {
        InitializeComponent();
        DataContext = _viewModel = viewModel;
        Loaded += async (_, _) => await viewModel.LoadCommand.ExecuteAsync(null);
    }

    private async void Delete_Click(object sender, RoutedEventArgs e)
    {
        if (_viewModel.Editor is not { } editor || !_viewModel.DeleteCommand.CanExecute(null))
        {
            return;
        }

        var answer = MessageBox.Show(this, $"Delete the template \"{editor.Name}\"? Users already created from it are not affected.",
            "Delete template", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No);
        if (answer == MessageBoxResult.Yes)
        {
            await _viewModel.DeleteCommand.ExecuteAsync(null);
        }
    }
}
