using WinAdm.Core.Abstractions;
using WinAdm.Core.Model;

namespace WinAdm.Core.Onboarding;

/// <summary>The resolved account plus what the admin should know before creating it.</summary>
public sealed record OnboardingPlan(
    OnboardingTemplate Template,
    NewUser User,
    MailboxSettings Mailbox,
    string? ManagerName,
    IReadOnlyList<string> Errors,
    IReadOnlyList<string> Warnings)
{
    public bool CanCreate => Errors.Count == 0;
}

/// <summary>
/// Turns a template and a request into a concrete account: expands the naming formats, makes UPN, SAM and mail
/// unique against the directory (anna.berg, anna.berg2, …) and checks for problems.
/// </summary>
public sealed class OnboardingPlanner
{
    public const int SamMaxLength = 20;
    public const int UpnPrefixMaxLength = 64;

    private readonly HashSet<string> _taken = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, UserSummary> _usersById = new(StringComparer.OrdinalIgnoreCase);

    /// <param name="directory">Everything currently in the directory. Only users are used.</param>
    /// <param name="extraTakenAddresses">Addresses that exist but are not on any user, such as group mail or proxy addresses.</param>
    public OnboardingPlanner(IEnumerable<DirectoryObject> directory, IEnumerable<string>? extraTakenAddresses = null)
    {
        foreach (var obj in directory)
        {
            switch (obj)
            {
                case UserSummary user:
                    _usersById[user.Id] = user;
                    _taken.Add(user.UserPrincipalName);
                    Add(user.Mail);
                    Add(user.SamAccountName is null ? null : "sam:" + user.SamAccountName);
                    break;
                case GroupSummary group:
                    Add(group.Mail);
                    break;
            }
        }

        foreach (var address in extraTakenAddresses ?? [])
        {
            Add(address);
        }

        void Add(string? value)
        {
            if (!string.IsNullOrWhiteSpace(value))
            {
                _taken.Add(value);
            }
        }
    }

    public OnboardingPlan Plan(OnboardingTemplate template, NewUserRequest request, string initialPassword)
    {
        var errors = new List<string>(template.Validate());
        var warnings = new List<string>();

        var first = request.FirstName.Trim();
        var last = request.LastName.Trim();
        if (first.Length == 0)
        {
            errors.Add("First name is required.");
        }

        if (last.Length == 0)
        {
            errors.Add("Last name is required.");
        }

        var naming = template.Naming;
        var domain = naming.Domain.Trim().ToLowerInvariant();
        var isAd = template.Home == AccountHome.ActiveDirectory;

        var upnBase = Truncate(Local(request.UserPrincipalNameOverride) ?? NameFormatter.FormatIdentifier(naming.UserPrincipalName, first, last), UpnPrefixMaxLength);
        var mailBase = Local(request.MailOverride) ?? NameFormatter.FormatIdentifier(naming.Mail, first, last);
        var samBase = isAd ? Local(request.SamAccountNameOverride) ?? NameFormatter.FormatIdentifier(naming.SamAccountName, first, last) : null;

        string upn = string.Empty, mail = string.Empty;
        string? sam = null;
        if (first.Length > 0 && last.Length > 0)
        {
            if (upnBase.Length == 0 || mailBase.Length == 0 || samBase is { Length: 0 })
            {
                errors.Add("The naming formats give an empty name for this person. Type the names in by hand.");
            }

            // Same number on every identifier keeps them recognisable: anna.berg2@ goes with annber2.
            var suffix = 1;
            for (; suffix < 100; suffix++)
            {
                var tag = suffix == 1 ? string.Empty : suffix.ToString(System.Globalization.CultureInfo.InvariantCulture);
                upn = $"{Truncate(upnBase, UpnPrefixMaxLength - tag.Length)}{tag}@{domain}";
                mail = $"{mailBase}{tag}@{domain}";
                sam = samBase is null ? null : Truncate(samBase, SamMaxLength - tag.Length) + tag;
                if (IsFree(upn) && IsFree(mail) && (sam is null || IsFree("sam:" + sam)))
                {
                    break;
                }
            }

            if (suffix == 100)
            {
                errors.Add("Could not find a free name. Type the UPN, SAM and mail in by hand.");
            }
            else if (suffix > 1)
            {
                warnings.Add($"{upnBase}@{domain} is taken, so the account gets number {suffix}.");
            }

        }

        string? managerId = null, managerName = null;
        if (!string.IsNullOrWhiteSpace(request.ManagerId))
        {
            if (_usersById.TryGetValue(request.ManagerId, out var manager))
            {
                managerId = manager.Id;
                managerName = manager.DisplayName;
                if (!manager.Enabled)
                {
                    warnings.Add($"The manager, {manager.DisplayName}, is disabled.");
                }
            }
            else
            {
                errors.Add("The manager was not found in the directory.");
            }
        }

        if (isAd)
        {
            warnings.Add("Licenses and the mailbox are set up after Entra Connect has synced the account.");
        }

        var aliases = template.Mailbox.AliasFormats
            .Select(f => NameFormatter.FormatAddress(f, first, last))
            .Where(a => !a.StartsWith('@') && !string.Equals(a, mail, StringComparison.OrdinalIgnoreCase))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        foreach (var alias in aliases.Where(a => !IsFree(a)))
        {
            errors.Add($"The alias {alias} is already in use.");
        }

        var user = new NewUser(
            DisplayName: NameFormatter.FormatDisplayName(naming.DisplayName, first, last),
            GivenName: first,
            Surname: last,
            UserPrincipalName: upn,
            SamAccountName: sam,
            Department: Pick(request.Department, template.Department),
            JobTitle: Pick(request.JobTitle, template.JobTitle),
            Office: Pick(request.Office, template.Office),
            Manager: managerId,
            MobilePhone: Override(request.MobilePhone),
            InitialPassword: initialPassword,
            MustChangePassword: template.MustChangePassword,
            Source: isAd ? DirectorySource.Hybrid : DirectorySource.EntraId,
            OrganizationalUnit: isAd ? template.OrganizationalUnit : null,
            Mail: mail,
            UsageLocation: Override(template.UsageLocation));

        if (template.Licenses.Count > 0 && string.IsNullOrWhiteSpace(template.UsageLocation))
        {
            errors.Add("Licenses need a usage location. Set one in the template.");
        }

        var mailbox = new MailboxSettings(aliases, template.Mailbox.Language, template.Mailbox.TimeZone, template.Mailbox.ArchiveEnabled);
        return new OnboardingPlan(template, user, mailbox, managerName, errors, warnings);
    }

    /// <summary>
    /// Marks a planned account's names as taken, so the next plan from this planner picks other ones.
    /// Used when many people are planned before any is created, such as an HR import.
    /// </summary>
    public void Reserve(OnboardingPlan plan)
    {
        foreach (var value in new[] { plan.User.UserPrincipalName, plan.User.Mail }.Concat(plan.Mailbox.Aliases))
        {
            if (!string.IsNullOrWhiteSpace(value))
            {
                _taken.Add(value);
            }
        }

        if (!string.IsNullOrWhiteSpace(plan.User.SamAccountName))
        {
            _taken.Add("sam:" + plan.User.SamAccountName);
        }
    }

    private bool IsFree(string value) => !_taken.Contains(value);

    private static string? Override(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    /// <summary>A typed-in name, without any @domain, cleaned like a generated one.</summary>
    private static string? Local(string? value)
    {
        var trimmed = Override(value);
        if (trimmed is null)
        {
            return null;
        }

        var at = trimmed.IndexOf('@');
        return NameFormatter.CleanIdentifier(at < 0 ? trimmed : trimmed[..at]);
    }

    private static string? Pick(string? requested, string? fallback) => Override(requested) ?? Override(fallback);

    private static string Truncate(string value, int max) => value.Length <= max ? value : value[..max].TrimEnd('.', '-', '_');
}
