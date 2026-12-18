using WinAdm.Core.Model;

namespace WinAdm.Demo;

/// <summary>
/// Made-up directory for a fictional company, generated from a fixed seed so every run looks the same.
/// Used in demo mode and in tests, since there is no real tenant to test against.
/// The constants describe the default company, Fabrikam; <see cref="Company"/> describes the one this instance holds.
/// </summary>
public sealed class DemoData
{
    public const string TenantName = "Fabrikam (demo)";
    public const string Domain = "fabrikam.example";
    public const string ForestName = "corp.fabrikam.example";

    /// <summary>Where offboarding moves leavers in the demo forest.</summary>
    public const string LeaversOu = "OU=Leavers,OU=Fabrikam,DC=corp,DC=fabrikam,DC=example";

    private static readonly string[] FirstNames =
    [
        "Anna", "Erik", "Maria", "Lars", "Karin", "Johan", "Sara", "Anders", "Emma", "Per",
        "Linnea", "Oskar", "Elin", "Nils", "Ida", "Gustav", "Hanna", "Mats", "Frida", "Olof",
        "Alex", "Sam", "Noor", "Ali", "Mina", "Leo", "Maja", "Hugo", "Ella", "Liam",
    ];

    private static readonly string[] LastNames =
    [
        "Andersson", "Johansson", "Karlsson", "Nilsson", "Eriksson", "Larsson", "Olsson", "Persson",
        "Svensson", "Gustafsson", "Pettersson", "Jonsson", "Lindberg", "Berg", "Holm", "Lund",
    ];

    private static readonly (string Name, string[] Titles)[] Departments =
    [
        ("Finance", ["Accountant", "Controller", "CFO"]),
        ("HR", ["HR Partner", "Recruiter", "HR Manager"]),
        ("IT", ["Service Desk Agent", "System Administrator", "IT Manager"]),
        ("Sales", ["Account Manager", "Sales Rep", "Sales Director"]),
        ("Operations", ["Coordinator", "Analyst", "Operations Manager"]),
        ("Marketing", ["Content Writer", "Designer", "Marketing Lead"]),
    ];

    private static readonly License E3 = new("05e9a617-0261-4cee-bb44-138d3ef5d965", "Microsoft 365 E3");
    private static readonly License F3 = new("66b55226-6b4f-492c-910c-a3b7a3c9d993", "Microsoft 365 F3");
    private static readonly License EmsE5 = new("b05e124f-c7cc-45a0-a6aa-8cf78c946968", "Enterprise Mobility + Security E5");

    private readonly Dictionary<string, UserDetails> _details = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, GroupSummary> _groups = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<DeviceSummary> _devices;
    private readonly Lock _lock = new();

    public DemoData(int userCount = 240, int seed = 4711)
        : this(DemoCompany.Fabrikam, userCount, seed)
    {
    }

    public DemoData(DemoCompany company)
        : this(company, company.UserCount, company.Seed)
    {
    }

    public DemoData(DemoCompany company, int userCount, int seed)
    {
        Company = company;
        var domain = company.Domain;
        var random = new Random(seed);
        var now = new DateTimeOffset(2026, 12, 1, 8, 0, 0, TimeSpan.Zero);

        var groups = new List<GroupSummary>();
        foreach (var (dept, _) in Departments)
        {
            groups.Add(new GroupSummary($"grp-{dept.ToLowerInvariant()}", $"SG-{dept}", DirectorySource.Hybrid, GroupType.Security, null, $"All staff in {dept}", 0));
            groups.Add(new GroupSummary($"m365-{dept.ToLowerInvariant()}", $"{dept} Team", DirectorySource.EntraId, GroupType.Microsoft365, $"{dept.ToLowerInvariant()}@{domain}", $"{dept} collaboration", 0));
        }

        groups.Add(new GroupSummary("grp-vpn", "SG-VPN-Users", DirectorySource.ActiveDirectory, GroupType.Security, null, "Remote access", 0));
        groups.Add(new GroupSummary("dl-all", "All Staff", DirectorySource.EntraId, GroupType.Distribution, $"all@{domain}", "Company-wide mail", 0));

        var members = groups.ToDictionary(g => g.Id, _ => 0);
        var users = new List<UserSummary>();
        var devices = new List<DeviceSummary>();
        var usedSam = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        for (var i = 0; i < userCount; i++)
        {
            var first = FirstNames[random.Next(FirstNames.Length)];
            var last = LastNames[random.Next(LastNames.Length)];
            var (dept, titles) = Departments[random.Next(Departments.Length)];
            var title = titles[random.Next(titles.Length)];

            var baseSam = (first[..Math.Min(3, first.Length)] + last[..3]).ToLowerInvariant();
            var sam = baseSam;
            for (var n = 2; !usedSam.Add(sam); n++)
            {
                sam = baseSam + n;
            }

            var cloudOnly = random.NextDouble() < 0.1;
            var source = cloudOnly ? DirectorySource.EntraId : DirectorySource.Hybrid;
            var enabled = random.NextDouble() > 0.05;
            var upn = $"{first}.{last}{(sam == baseSam ? "" : sam[baseSam.Length..])}@{domain}".ToLowerInvariant();
            var user = new UserSummary($"usr-{i:D4}", $"{first} {last}", source, upn, cloudOnly ? null : sam, upn, dept, title, enabled);
            users.Add(user);

            var userGroups = new List<GroupSummary>
            {
                groups.Single(g => g.Id == $"m365-{dept.ToLowerInvariant()}"),
                groups.Single(g => g.Id == "dl-all"),
            };
            if (!cloudOnly)
            {
                userGroups.Add(groups.Single(g => g.Id == $"grp-{dept.ToLowerInvariant()}"));
                if (random.NextDouble() < 0.4)
                {
                    userGroups.Add(groups.Single(g => g.Id == "grp-vpn"));
                }
            }

            foreach (var g in userGroups)
            {
                members[g.Id]++;
            }

            var licenses = dept == "Operations" && random.NextDouble() < 0.5 ? new[] { F3 } : new[] { E3, EmsE5 };
            var mfa = random.NextDouble() switch
            {
                < 0.12 => Array.Empty<MfaMethod>(),
                < 0.7 => [new MfaMethod("Microsoft Authenticator", "iPhone")],
                < 0.9 => [new MfaMethod("Microsoft Authenticator", "Android"), new MfaMethod("Phone", "+46 70 *** ** " + random.Next(10, 99))],
                _ => [new MfaMethod("FIDO2 security key", "YubiKey 5"), new MfaMethod("Microsoft Authenticator", "iPhone")],
            };

            var userDevices = new List<DeviceSummary>();
            var laptop = new DeviceSummary($"dev-{i:D4}-pc", $"{company.DevicePrefix}-PC-{i:D4}", cloudOnly ? DirectorySource.EntraId : DirectorySource.Hybrid,
                "Windows 11 Enterprise", upn, random.NextDouble() > 0.08, now.AddHours(-random.Next(1, 24 * 20)));
            userDevices.Add(laptop);
            if (random.NextDouble() < 0.5)
            {
                userDevices.Add(new DeviceSummary($"dev-{i:D4}-mob", $"{first}'s phone", DirectorySource.EntraId,
                    random.NextDouble() < 0.6 ? "iOS 26" : "Android 16", upn, true, now.AddHours(-random.Next(1, 72))));
            }

            devices.AddRange(userDevices);

            var lastSignIn = enabled ? now.AddHours(-random.Next(1, random.NextDouble() < 0.1 ? 24 * 120 : 24 * 7)) : now.AddDays(-random.Next(30, 400));
            var sync = cloudOnly ? SyncStatus.CloudOnly : random.NextDouble() < 0.03 ? SyncStatus.SyncError : SyncStatus.InSync;

            _details[user.Id] = new UserDetails(
                user,
                cloudOnly ? null : $"CN={first} {last},OU={dept},{company.UsersOu}",
                Manager: null,
                Office: random.NextDouble() < 0.5 ? "Stockholm" : "Gothenburg",
                MobilePhone: $"+46 70 {random.Next(100, 999)} {random.Next(10, 99)} {random.Next(10, 99)}",
                LockedOut: enabled && random.NextDouble() < 0.03,
                PasswordLastSet: now.AddDays(-random.Next(1, 180)),
                LastSignIn: lastSignIn,
                SyncStatus: sync,
                Groups: userGroups,
                Licenses: licenses,
                MfaMethods: mfa,
                Mailbox: new MailboxInfo(upn, [$"smtp:{sam}@{domain}"], enabled ? "UserMailbox" : "SharedMailbox", !enabled, null),
                Devices: userDevices);
        }

        foreach (var g in groups)
        {
            _groups[g.Id] = g with { MemberCount = members[g.Id] };
        }

        _devices = devices;
    }

    /// <summary>The made-up customer this directory belongs to.</summary>
    public DemoCompany Company { get; }

    /// <summary>Licenses the demo tenant owns, for assigning in onboarding and quick actions.</summary>
    public static IReadOnlyList<License> AvailableLicenses { get; } = [E3, F3, EmsE5];

    public IReadOnlyList<UserSummary> Users
    {
        get
        {
            lock (_lock)
            {
                return _details.Values.Select(d => d.Summary).OrderBy(u => u.Id, StringComparer.Ordinal).ToList();
            }
        }
    }

    public IReadOnlyList<GroupSummary> Groups
    {
        get
        {
            lock (_lock)
            {
                return _groups.Values.OrderBy(g => g.Id, StringComparer.Ordinal).ToList();
            }
        }
    }

    public IReadOnlyList<DeviceSummary> Devices
    {
        get
        {
            lock (_lock)
            {
                return [.. _devices];
            }
        }
    }

    public UserDetails? GetDetails(string userId)
    {
        lock (_lock)
        {
            return _details.GetValueOrDefault(userId);
        }
    }

    public GroupSummary? GetGroup(string groupId)
    {
        lock (_lock)
        {
            return _groups.GetValueOrDefault(groupId);
        }
    }

    /// <summary>Applies a change to one user under the data lock. Used by <see cref="DemoDirectoryWriter"/>.</summary>
    internal void Mutate(Action<MutableView> change)
    {
        lock (_lock)
        {
            change(new MutableView(this));
        }
    }

    /// <summary>Direct access to the stores. Only valid inside <see cref="Mutate"/>.</summary>
    internal readonly struct MutableView(DemoData data)
    {
        public Dictionary<string, UserDetails> Details => data._details;

        public Dictionary<string, GroupSummary> Groups => data._groups;
    }
}
