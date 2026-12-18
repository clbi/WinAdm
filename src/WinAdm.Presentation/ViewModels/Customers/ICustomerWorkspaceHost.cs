using WinAdm.Core.Profiles;

namespace WinAdm.Presentation.ViewModels.Customers;

/// <summary>Opens a customer's workspace (its main window and services). The WPF app implements it; tests fake it.</summary>
public interface ICustomerWorkspaceHost
{
    /// <summary>Shows <paramref name="profile"/>'s workspace, reusing it if it is already open. Throws if it cannot be opened.</summary>
    Task ActivateAsync(ConnectionProfile profile);

    /// <summary>Closes the workspace of a removed or edited customer, if it is open.</summary>
    void Close(string profileId);
}
