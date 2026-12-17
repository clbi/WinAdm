using System.Windows;

namespace WinAdm.App;

/// <summary>Outcome of an operation, with an optional one-time secret such as a new password.</summary>
public partial class ResultWindow : Window
{
    public ResultWindow(string title, string message, bool succeeded, string? secret)
    {
        InitializeComponent();
        Title = title;
        Heading.Text = succeeded ? title : $"{title} failed";
        Message.Text = message;
        if (secret is not null)
        {
            Secret.Text = secret;
            SecretPanel.Visibility = Visibility.Visible;
        }
    }

    private void OnCopy(object sender, RoutedEventArgs e) => Clipboard.SetText(Secret.Text);
}
