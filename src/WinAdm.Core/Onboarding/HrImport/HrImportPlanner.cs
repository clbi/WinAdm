using System.Globalization;
using System.Text;
using WinAdm.Core.Model;

namespace WinAdm.Core.Onboarding.HrImport;

/// <summary>The fields an HR file can fill in. Each maps to a column found by its header.</summary>
public enum HrField
{
    FirstName,
    LastName,
    Department,
    JobTitle,
    Office,
    MobilePhone,
    Manager,
    Template,
    UserPrincipalName,
    SamAccountName,
    Mail,
}

/// <summary>One person from the HR file, planned against the directory and the earlier rows of the same file.</summary>
public sealed record HrImportRow(
    int RowNumber,
    NewUserRequest Request,
    OnboardingTemplate? Template,
    OnboardingPlan? Plan,
    IReadOnlyList<string> Errors,
    IReadOnlyList<string> Warnings)
{
    public bool CanCreate => Errors.Count == 0 && Plan is { CanCreate: true };

    public string DisplayName => Plan?.User.DisplayName ?? $"{Request.FirstName} {Request.LastName}".Trim();
}

/// <summary>The whole file, planned. Nothing has been written.</summary>
public sealed record HrImportPlan(
    IReadOnlyList<HrImportRow> Rows,
    IReadOnlyDictionary<HrField, string> Columns,
    IReadOnlyList<string> IgnoredColumns,
    IReadOnlyList<string> FileErrors)
{
    public int ReadyCount => Rows.Count(r => r.CanCreate);
}

/// <summary>
/// Turns an HR spreadsheet into one onboarding plan per person. Columns are found by their headers (English or Swedish),
/// each row uses the template named in its Template column or the default one, managers are matched by UPN, mail or name,
/// and names are kept unique across the whole file, so two Anna Bergs become anna.berg and anna.berg2.
/// </summary>
public static class HrImportPlanner
{
    private static readonly Dictionary<HrField, string[]> HeaderNames = new()
    {
        [HrField.FirstName] = ["firstname", "givenname", "first", "förnamn", "fornamn"],
        [HrField.LastName] = ["lastname", "surname", "familyname", "last", "efternamn"],
        [HrField.Department] = ["department", "dept", "avdelning"],
        [HrField.JobTitle] = ["jobtitle", "title", "position", "titel", "befattning", "roll"],
        [HrField.Office] = ["office", "location", "site", "kontor", "ort"],
        [HrField.MobilePhone] = ["mobilephone", "mobile", "phone", "mobil", "mobiltelefon", "telefon"],
        [HrField.Manager] = ["manager", "manageremail", "managerupn", "managermail", "chef", "närmastechef"],
        [HrField.Template] = ["template", "templatename", "mall"],
        [HrField.UserPrincipalName] = ["upn", "userprincipalname"],
        [HrField.SamAccountName] = ["sam", "samaccountname"],
        [HrField.Mail] = ["mail", "emailaddress", "primarysmtpaddress"],
    };

    /// <summary>Which column holds each field. Headers that match nothing are returned as ignored.</summary>
    public static (Dictionary<HrField, int> Map, List<string> Ignored) MapColumns(IReadOnlyList<string> headers)
    {
        var map = new Dictionary<HrField, int>();
        var ignored = new List<string>();
        for (var i = 0; i < headers.Count; i++)
        {
            var key = Normalize(headers[i]);
            var match = HeaderNames.Where(p => p.Value.Contains(key)).Select(p => (HrField?)p.Key).FirstOrDefault();
            if (match is { } field && !map.ContainsKey(field))
            {
                map[field] = i;
            }
            else if (headers[i].Length > 0)
            {
                ignored.Add(headers[i]);
            }
        }

        return (map, ignored);
    }

    public static HrImportPlan Plan(
        HrTable table,
        IReadOnlyList<OnboardingTemplate> templates,
        OnboardingTemplate? defaultTemplate,
        IReadOnlyList<DirectoryObject> directory,
        Func<string> generatePassword)
    {
        var (map, ignored) = MapColumns(table.Headers);
        var columns = map.ToDictionary(p => p.Key, p => table.Headers[p.Value]);
        var fileErrors = new List<string>();
        if (!map.ContainsKey(HrField.FirstName) || !map.ContainsKey(HrField.LastName))
        {
            fileErrors.Add("The file needs a \"First name\" and a \"Last name\" column. Found: " + string.Join(", ", table.Headers) + ".");
            return new HrImportPlan([], columns, ignored, fileErrors);
        }

        if (table.Rows.Count == 0)
        {
            fileErrors.Add("The file has a header row but no people.");
        }

        var users = directory.OfType<UserSummary>().ToList();
        var planner = new OnboardingPlanner(directory);
        var seen = new Dictionary<string, int>(StringComparer.CurrentCultureIgnoreCase);
        var rows = new List<HrImportRow>();
        for (var index = 0; index < table.Rows.Count; index++)
        {
            var cells = table.Rows[index];
            string Get(HrField field) => map.TryGetValue(field, out var column) ? cells[column] : string.Empty;

            var rowNumber = index + 2; // As Excel numbers it: the header is row 1.
            var errors = new List<string>();
            var warnings = new List<string>();

            var template = ResolveTemplate(Get(HrField.Template), templates, defaultTemplate, errors);
            var managerId = ResolveManager(Get(HrField.Manager), users, errors);

            var request = new NewUserRequest(
                Get(HrField.FirstName),
                Get(HrField.LastName),
                Department: Get(HrField.Department),
                JobTitle: Get(HrField.JobTitle),
                Office: Get(HrField.Office),
                MobilePhone: Get(HrField.MobilePhone),
                ManagerId: managerId,
                UserPrincipalNameOverride: Get(HrField.UserPrincipalName),
                SamAccountNameOverride: Get(HrField.SamAccountName),
                MailOverride: Get(HrField.Mail));

            var person = $"{request.FirstName.Trim()} {request.LastName.Trim()}".Trim();
            if (person.Length > 0)
            {
                if (seen.TryGetValue(person, out var earlier))
                {
                    warnings.Add($"{person} is also on row {earlier}. Check that this is a different person.");
                }
                else
                {
                    seen[person] = rowNumber;
                }

                if (users.Any(u => string.Equals(u.DisplayName, person, StringComparison.CurrentCultureIgnoreCase)))
                {
                    warnings.Add($"An account named {person} already exists. Check that this person is new.");
                }
            }

            OnboardingPlan? plan = null;
            if (template is not null)
            {
                plan = planner.Plan(template, request, generatePassword());
                errors.AddRange(plan.Errors);
                warnings.AddRange(plan.Warnings.Where(w => !w.StartsWith("Licenses and the mailbox", StringComparison.Ordinal)));
                if (plan.CanCreate && errors.Count == 0)
                {
                    planner.Reserve(plan);
                }
            }

            rows.Add(new HrImportRow(rowNumber, request, template, plan, errors, warnings));
        }

        return new HrImportPlan(rows, columns, ignored, fileErrors);
    }

    /// <summary>A file with the headers HR import understands and two example rows, in the given list separator.</summary>
    public static string SampleCsv(string separator = ";")
    {
        var lines = new[]
        {
            new[] { "First name", "Last name", "Department", "Job title", "Office", "Mobile phone", "Manager", "Template" },
            new[] { "Anna", "Svensson", "Sales", "Account Manager", "Stockholm", "+46 70 123 45 67", "", "" },
            new[] { "Erik", "Lindqvist", "", "", "", "", "", "" },
        };
        return string.Join("\r\n", lines.Select(l => string.Join(separator, l.Select(c => Csv.Quote(c, separator))))) + "\r\n";
    }

    private static OnboardingTemplate? ResolveTemplate(string name, IReadOnlyList<OnboardingTemplate> templates, OnboardingTemplate? fallback, List<string> errors)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            if (fallback is null)
            {
                errors.Add("No template: the row names none and no default template is chosen.");
            }

            return fallback;
        }

        var match = templates.FirstOrDefault(t => string.Equals(t.Name, name.Trim(), StringComparison.CurrentCultureIgnoreCase))
            ?? templates.FirstOrDefault(t => string.Equals(t.Id, name.Trim(), StringComparison.OrdinalIgnoreCase));
        if (match is null)
        {
            errors.Add($"There is no template called \"{name.Trim()}\".");
        }

        return match;
    }

    private static string? ResolveManager(string value, List<UserSummary> users, List<string> errors)
    {
        value = value.Trim();
        if (value.Length == 0)
        {
            return null;
        }

        var exact = users.Where(u =>
                string.Equals(u.UserPrincipalName, value, StringComparison.OrdinalIgnoreCase)
                || string.Equals(u.Mail, value, StringComparison.OrdinalIgnoreCase)
                || string.Equals(u.SamAccountName, value, StringComparison.OrdinalIgnoreCase)
                || string.Equals(u.Id, value, StringComparison.OrdinalIgnoreCase))
            .ToList();
        var matches = exact.Count > 0 ? exact : users.Where(u => string.Equals(u.DisplayName, value, StringComparison.CurrentCultureIgnoreCase)).ToList();
        switch (matches.Count)
        {
            case 1:
                return matches[0].Id;
            case 0:
                errors.Add($"The manager \"{value}\" was not found. Use their UPN or mail address.");
                return null;
            default:
                errors.Add($"More than one person is called \"{value}\". Use the manager's UPN or mail address.");
                return null;
        }
    }

    private static string Normalize(string header)
    {
        var builder = new StringBuilder();
        foreach (var c in header.Trim().ToLower(CultureInfo.InvariantCulture))
        {
            if (char.IsLetterOrDigit(c))
            {
                builder.Append(c);
            }
        }

        return builder.ToString();
    }
}

/// <summary>Writing CSV that Excel opens.</summary>
public static class Csv
{
    public static string Quote(string value, string separator) =>
        value.Contains(separator, StringComparison.Ordinal) || value.Contains('"') || value.Contains('\n') || value.Contains('\r')
            ? "\"" + value.Replace("\"", "\"\"", StringComparison.Ordinal) + "\""
            : value;

    public static string Line(IEnumerable<string?> cells, string separator) =>
        string.Join(separator, cells.Select(c => Quote(c ?? string.Empty, separator)));
}
