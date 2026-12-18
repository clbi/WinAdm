namespace WinAdm.Presentation.Dialogs;

/// <summary>Asks where to save a file. The WPF app shows the Windows save dialog; tests answer directly.</summary>
public interface IFileSaveDialog
{
    /// <summary>The full path the admin picked, or null if they cancelled.</summary>
    /// <param name="fileTypeName">Shown in the file type list, for example "CSV (Excel)".</param>
    /// <param name="extension">With the dot, for example ".csv".</param>
    string? AskForSavePath(string title, string suggestedFileName, string fileTypeName, string extension);
}
