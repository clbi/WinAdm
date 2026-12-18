using System.Windows;
using WinAdm.Presentation.ViewModels.Customers;

namespace WinAdm.App;

public partial class CustomersWindow : Window
{
    public CustomersWindow(CustomersViewModel viewModel)
    {
        InitializeComponent();
        DataContext = viewModel;
    }
}
