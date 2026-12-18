namespace WinAdm.Demo;

/// <summary>
/// One made-up customer for demo mode. WinAdm ships two, so switching between customers can be tried without a tenant.
/// </summary>
/// <param name="Key">Stable identifier stored in connection profiles.</param>
/// <param name="Name">Company name, also the top OU in its forest.</param>
public sealed record DemoCompany(string Key, string Name, string Domain, string ForestName, string DevicePrefix, int Seed, int UserCount)
{
    public static DemoCompany Fabrikam { get; } = new("fabrikam", "Fabrikam", "fabrikam.example", "corp.fabrikam.example", "FAB", 4711, 240);

    public static DemoCompany Northwind { get; } = new("northwind", "Northwind Traders", "northwind.example", "ad.northwind.example", "NWT", 1848, 90);

    public static IReadOnlyList<DemoCompany> All { get; } = [Fabrikam, Northwind];

    public string TenantName => $"{Name} (demo)";

    public string RootOu => $"OU={Name},{string.Join(",", ForestName.Split('.').Select(part => "DC=" + part))}";

    public string UsersOu => $"OU=Users,{RootOu}";

    /// <summary>Where offboarding moves leavers in this company's forest.</summary>
    public string LeaversOu => $"OU=Leavers,{RootOu}";

    /// <summary>The company with this key, or Fabrikam when the key is unknown or missing.</summary>
    public static DemoCompany Find(string? key) =>
        All.FirstOrDefault(c => string.Equals(c.Key, key, StringComparison.OrdinalIgnoreCase)) ?? Fabrikam;
}
