using System.Windows;
using Microsoft.Win32;
using WinAdm.Presentation.Dialogs;

namespace WinAdm.App;

public sealed class WpfFileSaveDialog : IFileSaveDialog
{
    public string? AskForSavePath(string title, string suggestedFileName, string fileTypeName, string extension)
    {
        var dialog = new SaveFileDialog
        {
            Title = title,
            FileName = suggestedFileName,
            DefaultExt = extension,
            AddExtension = true,
            OverwritePrompt = true,
            Filter = $"{fileTypeName} (*{extension})|*{extension}|All files (*.*)|*.*",
        };

        // Owned by the active window (the change log), so the dialog opens on top of it.
        var owner = Application.Current.Windows.OfType<Window>().FirstOrDefault(w => w.IsActive) ?? Application.Current.MainWindow;
        return dialog.ShowDialog(owner) == true ? dialog.FileName : null;
    }
}
