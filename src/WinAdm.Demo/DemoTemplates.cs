using WinAdm.Core.Onboarding;

namespace WinAdm.Demo;

/// <summary>Starter templates for the demo company, written to the template folder the first time demo mode runs.</summary>
public static class DemoTemplates
{
    private const string Domain = DemoData.Domain;

    public static IReadOnlyList<OnboardingTemplate> All { get; } =
    [
        new(
            "demo-sales",
            "Sales staff",
            "Account managers and sales reps. Hybrid account, E3 + EMS, VPN.",
            AccountHome.ActiveDirectory,
            DemoOnboardingCatalog.DepartmentOu("Sales"),
            new NamingRules(Domain: Domain),
            [new("grp-sales", "SG-Sales"), new("m365-sales", "Sales Team"), new("grp-vpn", "SG-VPN-Users"), new("dl-all", "All Staff")],
            [new("05e9a617-0261-4cee-bb44-138d3ef5d965", "Microsoft 365 E3"), new("b05e124f-c7cc-45a0-a6aa-8cf78c946968", "Enterprise Mobility + Security E5")],
            new TemplateMailbox(["{f}{last}@" + Domain, "{first}.{last}@sales." + Domain], "sv-SE", "W. Europe Standard Time", ArchiveEnabled: true),
            Department: "Sales",
            JobTitle: "Account Manager",
            Office: "Stockholm",
            Scripts: [new(DemoScripts.HomeFolderId, "Create home folder")]),
        new(
            "demo-operations",
            "Operations frontline",
            "Warehouse and field staff. Hybrid account with an F3 license.",
            AccountHome.ActiveDirectory,
            DemoOnboardingCatalog.DepartmentOu("Operations"),
            new NamingRules(SamAccountName: "{f}{last:6}", Domain: Domain),
            [new("grp-operations", "SG-Operations"), new("m365-operations", "Operations Team"), new("dl-all", "All Staff")],
            [new("66b55226-6b4f-492c-910c-a3b7a3c9d993", "Microsoft 365 F3")],
            new TemplateMailbox([], "sv-SE", "W. Europe Standard Time"),
            Department: "Operations",
            JobTitle: "Coordinator",
            Office: "Gothenburg"),
        new(
            "demo-contractor",
            "Cloud-only contractor",
            "External consultants. Cloud-only account, no AD, ext. in the display name.",
            AccountHome.CloudOnly,
            null,
            new NamingRules(DisplayName: "{First} {Last} (ext.)", UserPrincipalName: "ext.{first}.{last}", Mail: "ext.{first}.{last}", Domain: Domain),
            [new("m365-it", "IT Team")],
            [new("05e9a617-0261-4cee-bb44-138d3ef5d965", "Microsoft 365 E3")],
            new TemplateMailbox([], "en-US", "W. Europe Standard Time"),
            JobTitle: "Consultant",
            MustChangePassword: true),
    ];

    /// <summary>Saves the starter templates if the store is empty, so a first-time demo has something to show.</summary>
    public static async Task SeedAsync(ITemplateStore store, CancellationToken cancellationToken = default)
    {
        if ((await store.ListAsync(cancellationToken).ConfigureAwait(false)).Count > 0)
        {
            return;
        }

        foreach (var template in All)
        {
            await store.SaveAsync(template, cancellationToken).ConfigureAwait(false);
        }
    }
}
