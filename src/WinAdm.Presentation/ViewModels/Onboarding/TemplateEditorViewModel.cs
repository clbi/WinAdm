using System.Collections.ObjectModel;
using System.ComponentModel;
using CommunityToolkit.Mvvm.ComponentModel;
using WinAdm.Core.Model;
using WinAdm.Core.Onboarding;
using WinAdm.Core.Scripts;

namespace WinAdm.Presentation.ViewModels.Onboarding;

/// <summary>Edits one template. Changes stay here until <see cref="ToTemplate"/> is saved.</summary>
public sealed partial class TemplateEditorViewModel : ObservableObject
{
    private const string SampleFirst = "Åsa";
    private const string SampleLast = "Öberg";

    private readonly OnboardingTemplate _original;

    public TemplateEditorViewModel(OnboardingTemplate template, IReadOnlyList<GroupSummary> groups, IReadOnlyList<AvailableLicense> licenses, IReadOnlyList<CustomScript>? scripts = null)
    {
        _original = template;
        Name = template.Name;
        Description = template.Description ?? string.Empty;
        IsCloudOnly = template.Home == AccountHome.CloudOnly;
        OrganizationalUnit = template.OrganizationalUnit ?? string.Empty;
        Domain = template.Naming.Domain;
        DisplayNameFormat = template.Naming.DisplayName;
        UpnFormat = template.Naming.UserPrincipalName;
        SamFormat = template.Naming.SamAccountName;
        MailFormat = template.Naming.Mail;
        Department = template.Department ?? string.Empty;
        JobTitle = template.JobTitle ?? string.Empty;
        Office = template.Office ?? string.Empty;
        UsageLocation = template.UsageLocation ?? string.Empty;
        MustChangePassword = template.MustChangePassword;
        AliasFormats = string.Join(Environment.NewLine, template.Mailbox.AliasFormats);
        MailboxLanguage = template.Mailbox.Language ?? string.Empty;
        MailboxTimeZone = template.Mailbox.TimeZone ?? string.Empty;
        ArchiveEnabled = template.Mailbox.ArchiveEnabled;

        // Keep groups and licenses the template names even if they are gone from the directory, so saving never drops them silently.
        var selectedGroups = template.Groups.ToDictionary(g => g.Id, StringComparer.OrdinalIgnoreCase);
        foreach (var g in groups.OrderBy(g => g.DisplayName, StringComparer.CurrentCultureIgnoreCase))
        {
            Groups.Add(new SelectableItem(g.Id, g.DisplayName, $"{g.Type} · {Formatting.Source(g.Source)}") { IsSelected = selectedGroups.Remove(g.Id) });
        }

        foreach (var missing in selectedGroups.Values)
        {
            Groups.Insert(0, new SelectableItem(missing.Id, missing.DisplayName, "Not found in the directory") { IsSelected = true });
        }

        var selectedLicenses = template.Licenses.ToDictionary(l => l.SkuId, StringComparer.OrdinalIgnoreCase);
        foreach (var l in licenses.OrderBy(l => l.Name, StringComparer.CurrentCultureIgnoreCase))
        {
            Licenses.Add(new SelectableItem(l.SkuId, l.Name, $"{l.Available} available") { IsSelected = selectedLicenses.Remove(l.SkuId) });
        }

        foreach (var missing in selectedLicenses.Values)
        {
            Licenses.Insert(0, new SelectableItem(missing.SkuId, missing.Name, "Not found in the tenant") { IsSelected = true });
        }

        var selectedScripts = template.ScriptSteps.ToDictionary(x => x.Id, StringComparer.OrdinalIgnoreCase);
        foreach (var x in (scripts ?? []).OrderBy(x => x.Name, StringComparer.CurrentCultureIgnoreCase))
        {
            Scripts.Add(new SelectableItem(x.Id, x.Name, x.Description) { IsSelected = selectedScripts.Remove(x.Id) });
        }

        foreach (var missing in selectedScripts.Values)
        {
            Scripts.Insert(0, new SelectableItem(missing.Id, missing.Name, "Script not found; it is skipped") { IsSelected = true });
        }

        foreach (var item in Groups.Concat(Licenses).Concat(Scripts))
        {
            item.PropertyChanged += (_, _) => Touch();
        }

        IsDirty = false;
    }

    public string Id => _original.Id;

    public ObservableCollection<SelectableItem> Groups { get; } = [];

    public ObservableCollection<SelectableItem> Licenses { get; } = [];

    /// <summary>Custom scripts to run after the account is created.</summary>
    public ObservableCollection<SelectableItem> Scripts { get; } = [];

    [ObservableProperty] public partial string Name { get; set; }
    [ObservableProperty] public partial string Description { get; set; }
    [ObservableProperty] public partial bool IsCloudOnly { get; set; }
    [ObservableProperty] public partial string OrganizationalUnit { get; set; }
    [ObservableProperty] public partial string Domain { get; set; }
    [ObservableProperty] public partial string DisplayNameFormat { get; set; }
    [ObservableProperty] public partial string UpnFormat { get; set; }
    [ObservableProperty] public partial string SamFormat { get; set; }
    [ObservableProperty] public partial string MailFormat { get; set; }
    [ObservableProperty] public partial string Department { get; set; }
    [ObservableProperty] public partial string JobTitle { get; set; }
    [ObservableProperty] public partial string Office { get; set; }
    [ObservableProperty] public partial string UsageLocation { get; set; }
    [ObservableProperty] public partial bool MustChangePassword { get; set; }

    /// <summary>One alias format per line, for example <c>{f}{last}@contoso.com</c>.</summary>
    [ObservableProperty] public partial string AliasFormats { get; set; }
    [ObservableProperty] public partial string MailboxLanguage { get; set; }
    [ObservableProperty] public partial string MailboxTimeZone { get; set; }
    [ObservableProperty] public partial bool ArchiveEnabled { get; set; }

    [ObservableProperty]
    public partial bool IsDirty { get; private set; }

    public IReadOnlyList<string> Errors => ToTemplate().Validate();

    /// <summary>What the naming rules give for a sample name, so the admin sees the effect while typing.</summary>
    public string NamingExample
    {
        get
        {
            var t = ToTemplate();
            if (t.Validate().Any(e => e.Contains("format", StringComparison.Ordinal)))
            {
                return "Fix the formats to see an example.";
            }

            var domain = string.IsNullOrWhiteSpace(t.Naming.Domain) ? "domain" : t.Naming.Domain.Trim().ToLowerInvariant();
            var parts = new List<string>
            {
                $"Display name: {NameFormatter.FormatDisplayName(t.Naming.DisplayName, SampleFirst, SampleLast)}",
                $"UPN: {NameFormatter.FormatIdentifier(t.Naming.UserPrincipalName, SampleFirst, SampleLast)}@{domain}",
            };
            if (!IsCloudOnly)
            {
                parts.Add($"SAM: {NameFormatter.FormatIdentifier(t.Naming.SamAccountName, SampleFirst, SampleLast)}");
            }

            parts.Add($"Mail: {NameFormatter.FormatIdentifier(t.Naming.Mail, SampleFirst, SampleLast)}@{domain}");
            parts.AddRange(t.Mailbox.AliasFormats.Where(a => a.Contains('@')).Select(a => $"Alias: {NameFormatter.FormatAddress(a, SampleFirst, SampleLast)}"));
            return $"For {SampleFirst} {SampleLast}:{Environment.NewLine}{string.Join(Environment.NewLine, parts)}";
        }
    }

    public OnboardingTemplate ToTemplate() => _original with
    {
        Name = Name.Trim(),
        Description = Blank(Description),
        Home = IsCloudOnly ? AccountHome.CloudOnly : AccountHome.ActiveDirectory,
        OrganizationalUnit = IsCloudOnly ? null : Blank(OrganizationalUnit),
        Naming = new NamingRules(DisplayNameFormat.Trim(), UpnFormat.Trim(), SamFormat.Trim(), MailFormat.Trim(), Domain.Trim()),
        Groups = Groups.Where(g => g.IsSelected).Select(g => new TemplateGroup(g.Id, g.Name)).ToList(),
        Licenses = Licenses.Where(l => l.IsSelected).Select(l => new TemplateLicense(l.Id, l.Name)).ToList(),
        Mailbox = new TemplateMailbox(
            AliasFormats.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList(),
            Blank(MailboxLanguage),
            Blank(MailboxTimeZone),
            ArchiveEnabled),
        Department = Blank(Department),
        JobTitle = Blank(JobTitle),
        Office = Blank(Office),
        UsageLocation = Blank(UsageLocation)?.ToUpperInvariant(),
        MustChangePassword = MustChangePassword,
        Scripts = Scripts.Any(x => x.IsSelected) ? Scripts.Where(x => x.IsSelected).Select(x => new TemplateScript(x.Id, x.Name)).ToList() : null,
    };

    protected override void OnPropertyChanged(PropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);
        if (e.PropertyName is not (nameof(IsDirty) or nameof(Errors) or nameof(NamingExample)))
        {
            Touch();
        }
    }

    internal void MarkSaved() => IsDirty = false;

    internal void Touch()
    {
        IsDirty = true;
        OnPropertyChanged(nameof(Errors));
        OnPropertyChanged(nameof(NamingExample));
    }

    private static string? Blank(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}
