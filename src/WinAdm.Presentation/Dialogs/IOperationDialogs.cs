using WinAdm.Core.Abstractions;

namespace WinAdm.Presentation.Dialogs;

/// <summary>The dialogs an operation needs. The WPF app shows windows; tests answer directly.</summary>
public interface IOperationDialogs
{
    /// <summary>Shows what will change and returns true if the admin chose to run it.</summary>
    Task<bool> ConfirmAsync(string title, IReadOnlyList<PlannedChange> changes);

    /// <summary>Shows the outcome. <paramref name="secret"/> (a new password) is shown once, for copying.</summary>
    Task ShowResultAsync(string title, string message, bool succeeded, string? secret = null);
}
