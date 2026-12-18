using System.Windows;
using WinAdm.Presentation.ViewModels.Devices;

namespace WinAdm.App;

/// <summary>Intune devices for one user: compliance, remote actions, BitLocker keys and LAPS password.</summary>
public partial class DevicesWindow : Window
{
    public DevicesWindow(DevicesViewModel viewModel)
    {
        InitializeComponent();
        DataContext = viewModel;
        Loaded += async (_, _) => await viewModel.LoadAsync();
    }
}
