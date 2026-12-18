using WinAdm.Core.Abstractions;

namespace WinAdm.Presentation.Dialogs;

/// <summary>A confirmation for actions that cannot be undone, such as wiping a device: the admin must type a word to go ahead.</summary>
public interface ITypedConfirmation
{
    /// <summary>Shows what will change and returns true only if the admin typed <paramref name="mustType"/> exactly and confirmed.</summary>
    Task<bool> ConfirmTypedAsync(string title, IReadOnlyList<PlannedChange> changes, string mustType);
}
