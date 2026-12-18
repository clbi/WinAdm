using WinAdm.Core.Abstractions;
using WinAdm.Core.Profiles;
using WinAdm.Demo;

namespace WinAdm.Composition;

/// <summary>The built-in demo customers, one profile per <see cref="DemoCompany"/>.</summary>
public static class DemoProfiles
{
    public const string FabrikamId = "demo-fabrikam";

    public static IReadOnlyList<ConnectionProfile> All { get; } = DemoCompany.All
        .Select(c => new ConnectionProfile { Id = "demo-" + c.Key, Name = c.TenantName, Mode = ConnectionMode.Demo, DemoCompany = c.Key, ForestName = c.ForestName, LeaversOu = c.LeaversOu })
        .ToList();

    /// <summary>Choices for the demo company in the customer editor: key and display name.</summary>
    public static IReadOnlyList<KeyValuePair<string, string>> Companies { get; } =
        DemoCompany.All.Select(c => KeyValuePair.Create(c.Key, c.Name)).ToList();
}
