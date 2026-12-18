namespace WinAdm.Core.Onboarding;

/// <summary>Where a template creates new accounts.</summary>
public enum AccountHome
{
    /// <summary>In on-prem AD, synced to Entra ID by Entra Connect.</summary>
    ActiveDirectory,

    /// <summary>Directly in Entra ID.</summary>
    CloudOnly,
}

/// <summary>A group the template adds new users to. The name is kept so the template reads well even if the group is gone.</summary>
public sealed record TemplateGroup(string Id, string DisplayName);

/// <summary>A license the template assigns. The name is kept for display.</summary>
public sealed record TemplateLicense(string SkuId, string Name);

/// <summary>A custom script the template runs after the account is created. The name is kept for display.</summary>
public sealed record TemplateScript(string Id, string Name);

/// <summary>
/// How identifiers are built from a person's name. See <see cref="NameFormatter"/> for the tokens.
/// UPN, SAM and mail formats give the part before the @; the domain is separate.
/// </summary>
public sealed record NamingRules(
    string DisplayName = "{First} {Last}",
    string UserPrincipalName = "{first}.{last}",
    string SamAccountName = "{first:3}{last:3}",
    string Mail = "{first}.{last}",
    string Domain = "")
{
    public static NamingRules Default { get; } = new();
}

/// <summary>Mailbox settings in a template. Alias formats use the same tokens as <see cref="NamingRules"/> and include the domain.</summary>
public sealed record TemplateMailbox(
    IReadOnlyList<string> AliasFormats,
    string? Language = "en-US",
    string? TimeZone = "W. Europe Standard Time",
    bool ArchiveEnabled = false)
{
    public static TemplateMailbox Default { get; } = new([]);
}

/// <summary>
/// A saved recipe for a new employee: where the account goes, what it is called, which groups and licenses it gets
/// and how its mailbox is set up. Stored as JSON on the admin's machine.
/// </summary>
public sealed record OnboardingTemplate(
    string Id,
    string Name,
    string? Description,
    AccountHome Home,
    string? OrganizationalUnit,
    NamingRules Naming,
    IReadOnlyList<TemplateGroup> Groups,
    IReadOnlyList<TemplateLicense> Licenses,
    TemplateMailbox Mailbox,
    string? Department = null,
    string? JobTitle = null,
    string? Office = null,
    string? UsageLocation = "SE",
    bool MustChangePassword = true,
    IReadOnlyList<TemplateScript>? Scripts = null)
{
    /// <summary>Scripts to run after the account is created, in order. Never null.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public IReadOnlyList<TemplateScript> ScriptSteps => Scripts ?? [];

    public static OnboardingTemplate CreateNew(string name, string domain) => new(
        Guid.NewGuid().ToString("N"),
        name,
        null,
        AccountHome.ActiveDirectory,
        null,
        NamingRules.Default with { Domain = domain },
        [],
        [],
        TemplateMailbox.Default);

    /// <summary>Problems that stop the template from being used. Empty when it is valid.</summary>
    public IReadOnlyList<string> Validate()
    {
        var errors = new List<string>();
        if (string.IsNullOrWhiteSpace(Name))
        {
            errors.Add("The template needs a name.");
        }

        if (string.IsNullOrWhiteSpace(Naming.Domain))
        {
            errors.Add("Choose a domain for UPN and mail.");
        }

        if (Home == AccountHome.ActiveDirectory && string.IsNullOrWhiteSpace(OrganizationalUnit))
        {
            errors.Add("AD accounts need an OU.");
        }

        if (Home == AccountHome.ActiveDirectory && string.IsNullOrWhiteSpace(Naming.SamAccountName))
        {
            errors.Add("AD accounts need a SAM account name format.");
        }

        foreach (var (label, format) in new[]
                 {
                     ("Display name", Naming.DisplayName),
                     ("UPN", Naming.UserPrincipalName),
                     ("Mail", Naming.Mail),
                     ("SAM account name", Naming.SamAccountName),
                 })
        {
            if (!string.IsNullOrWhiteSpace(format) && NameFormatter.FindError(format) is { } error)
            {
                errors.Add($"{label} format: {error}");
            }
        }

        foreach (var alias in Mailbox.AliasFormats)
        {
            if (!alias.Contains('@'))
            {
                errors.Add($"Alias \"{alias}\" needs a domain, for example {{first}}@{(string.IsNullOrWhiteSpace(Naming.Domain) ? "contoso.com" : Naming.Domain)}.");
            }
            else if (NameFormatter.FindError(alias) is { } error)
            {
                errors.Add($"Alias \"{alias}\": {error}");
            }
        }

        return errors;
    }
}
