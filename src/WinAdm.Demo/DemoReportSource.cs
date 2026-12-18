using WinAdm.Core.Model;
using WinAdm.Core.Reports;

namespace WinAdm.Demo;

/// <summary>
/// Security and license facts for the demo tenant. Accounts and licenses come from <see cref="DemoData"/>, so
/// changes made in the demo (such as disabling a user) show up here. Roles, risky sign-ins and spare seats are
/// made up from a fixed seed so every run looks the same.
/// </summary>
public sealed class DemoReportSource(DemoData data) : ISecurityReportSource, ILicenseReportSource
{
    /// <summary>The date the demo directory was generated for (same as in <see cref="DemoData"/>), so "days since" stays stable.</summary>
    public static readonly DateTimeOffset ReferenceTime = new(2026, 12, 1, 8, 0, 0, TimeSpan.Zero);

    private const string GlobalAdmin = "62e90394-69f5-4237-9190-012177145e10";
    private const string UserAdmin = "fe930be7-5e62-47db-91af-98c3a49a38b1";
    private const string ExchangeAdmin = "29232cdf-9323-42fd-ade2-1d097af3e4de";
    private const string HelpdeskAdmin = "729827e3-9c14-49f7-bb1b-9608f156bbb8";
    private const string SecurityAdmin = "194ae4cb-b126-40b2-bd5b-6091b380977d";
    private const string GlobalReader = "f2ef992c-3afb-46b9-b7cf-a126ee74c451";
    private const string ReportsReader = "4a5d8f65-41da-4de4-8968-e035b65339cf";

    /// <summary>Seats bought on top of what is assigned, per SKU part number.</summary>
    private static readonly Dictionary<string, (string PartNumber, int Spare)> Skus = new(StringComparer.OrdinalIgnoreCase)
    {
        ["05e9a617-0261-4cee-bb44-138d3ef5d965"] = ("SPE_E3", 18),
        ["66b55226-6b4f-492c-910c-a3b7a3c9d993"] = ("SPE_F1", 7),
        ["b05e124f-c7cc-45a0-a6aa-8cf78c946968"] = ("EMSPREMIUM", 12),
    };

    private static readonly (string Location, string Ip)[] RiskyPlaces =
    [
        ("Lagos, NG", "102.89.34.12"), ("Moscow, RU", "95.165.8.44"), ("Amsterdam, NL", "185.220.101.7"),
        ("São Paulo, BR", "177.71.200.3"), ("Hanoi, VN", "14.162.33.90"), ("Stockholm, SE", "81.230.12.5"),
    ];

    private static readonly string[] RiskTypes =
    [
        "Unfamiliar sign-in properties", "Anonymous IP address", "Atypical travel", "Password spray", "Malicious IP address",
    ];

    public Task<SecurityData> GetSecurityDataAsync(CancellationToken cancellationToken = default)
    {
        var details = AllDetails();
        var accounts = details.Select(d => new AccountSecurityInfo(
            d.Summary,
            d.LastSignIn,
            d.PasswordLastSet,
            PasswordNeverExpires: Hash(d.Summary.Id) % 25 == 0,
            HasMfa: d.MfaMethods.Count > 0,
            MfaMethods: [.. d.MfaMethods.Select(m => m.Type)])).ToList();

        return Task.FromResult(new SecurityData(accounts, BuildRoles(details), BuildRiskySignIns(details), []) { AsOf = ReferenceTime });
    }

    public Task<LicenseData> GetLicenseDataAsync(CancellationToken cancellationToken = default)
    {
        var details = AllDetails();
        var users = details
            .Where(d => d.Licenses.Count > 0)
            .Select(d => new LicensedUser(d.Summary, d.LastSignIn, [.. d.Licenses.Select(l => l.SkuId)]))
            .ToList();

        var licenses = DemoData.AvailableLicenses.Select(l =>
        {
            var consumed = users.Count(u => u.SkuIds.Contains(l.SkuId, StringComparer.OrdinalIgnoreCase));
            var (partNumber, spare) = Skus.GetValueOrDefault(l.SkuId, (l.Name, 0));
            return new SubscribedLicense(l.SkuId, partNumber, l.Name, consumed + spare, consumed);
        }).ToList();

        return Task.FromResult(new LicenseData(licenses, users) { AsOf = ReferenceTime });
    }

    private List<UserDetails> AllDetails() =>
        data.Users.Select(u => data.GetDetails(u.Id)).OfType<UserDetails>().ToList();

    /// <summary>The IT department holds the admin roles; a few others hold read-only roles.</summary>
    private static List<RoleAssignment> BuildRoles(IReadOnlyList<UserDetails> details)
    {
        var roles = new List<RoleAssignment>();
        void Add(UserSummary u, string templateId, string name, RoleAssignmentType type) =>
            roles.Add(new RoleAssignment(u.Id, u.DisplayName, u.UserPrincipalName, "User", templateId, name, type));

        var it = details.Where(d => d.Summary.Department == "IT").Select(d => d.Summary).ToList();
        foreach (var user in it)
        {
            switch (user.JobTitle)
            {
                case "IT Manager":
                    Add(user, GlobalAdmin, "Global Administrator", Hash(user.Id) % 2 == 0 ? RoleAssignmentType.Active : RoleAssignmentType.Eligible);
                    break;
                case "System Administrator":
                    Add(user, Hash(user.Id) % 3 == 0 ? ExchangeAdmin : UserAdmin, Hash(user.Id) % 3 == 0 ? "Exchange Administrator" : "User Administrator", RoleAssignmentType.Active);
                    if (Hash(user.Id) % 4 == 0)
                    {
                        Add(user, SecurityAdmin, "Security Administrator", RoleAssignmentType.Eligible);
                    }

                    break;
                case "Service Desk Agent":
                    Add(user, HelpdeskAdmin, "Helpdesk Administrator", RoleAssignmentType.Active);
                    break;
            }
        }

        foreach (var user in details.Where(d => d.Summary.JobTitle is "CFO" or "Controller").Take(3).Select(d => d.Summary))
        {
            Add(user, user.JobTitle == "CFO" ? GlobalReader : ReportsReader, user.JobTitle == "CFO" ? "Global Reader" : "Reports Reader", RoleAssignmentType.Active);
        }

        // A break-glass style account that is not a person: shows how non-user principals look.
        roles.Add(new RoleAssignment("sp-backup", "Backup service (app)", null, "ServicePrincipal", ExchangeAdmin, "Exchange Administrator", RoleAssignmentType.Active));
        return roles;
    }

    private static List<RiskySignIn> BuildRiskySignIns(IReadOnlyList<UserDetails> details)
    {
        var random = new Random(1234);
        var now = ReferenceTime;
        var enabled = details.Where(d => d.Summary.Enabled).ToList();
        var result = new List<RiskySignIn>();
        for (var i = 0; i < 14 && enabled.Count > 0; i++)
        {
            var user = enabled[random.Next(enabled.Count)].Summary;
            var (location, ip) = RiskyPlaces[random.Next(RiskyPlaces.Length)];
            var level = random.NextDouble() switch { < 0.2 => RiskLevel.High, < 0.6 => RiskLevel.Medium, _ => RiskLevel.Low };
            result.Add(new RiskySignIn(
                user.Id, user.DisplayName, user.UserPrincipalName,
                now.AddHours(-random.Next(1, 24 * 40)),
                level,
                RiskTypes[random.Next(RiskTypes.Length)],
                ip,
                location,
                random.NextDouble() < 0.3 ? "Remediated" : "At risk"));
        }

        return result;
    }

    /// <summary>Stable across runs and .NET versions, unlike string.GetHashCode.</summary>
    private static int Hash(string value)
    {
        var hash = 17;
        foreach (var c in value)
        {
            hash = unchecked((hash * 31) + c);
        }

        return hash & int.MaxValue;
    }
}
