using WinAdm.Core.Model;
using WinAdm.Core.Onboarding;

namespace WinAdm.Core.Tests;

public class OnboardingPlannerTests
{
    private const string Ou = "OU=Sales,OU=Users,DC=corp,DC=contoso,DC=com";

    private static readonly OnboardingTemplate Template = OnboardingTemplate.CreateNew("Sales", "contoso.com") with
    {
        OrganizationalUnit = Ou,
        Department = "Sales",
        Groups = [new TemplateGroup("grp-sales", "SG-Sales")],
        Licenses = [new TemplateLicense("sku-e3", "Microsoft 365 E3")],
        Mailbox = new TemplateMailbox(["{f}{last}@contoso.com"], "sv-SE", "W. Europe Standard Time", ArchiveEnabled: true),
    };

    private static UserSummary User(string id, string upn, string? sam, bool enabled = true) =>
        new(id, upn, DirectorySource.Hybrid, upn, sam, upn, null, null, enabled);

    [Fact]
    public void Builds_names_from_the_template()
    {
        var plan = new OnboardingPlanner([]).Plan(Template, new NewUserRequest("Åsa", "Öberg", JobTitle: "Sales Rep"), "pw");

        Assert.True(plan.CanCreate, string.Join(" ", plan.Errors));
        Assert.Equal("Åsa Öberg", plan.User.DisplayName);
        Assert.Equal("asa.oberg@contoso.com", plan.User.UserPrincipalName);
        Assert.Equal("asaobe", plan.User.SamAccountName);
        Assert.Equal("asa.oberg@contoso.com", plan.User.Mail);
        Assert.Equal(Ou, plan.User.OrganizationalUnit);
        Assert.Equal(DirectorySource.Hybrid, plan.User.Source);
        Assert.Equal("Sales", plan.User.Department);
        Assert.Equal("Sales Rep", plan.User.JobTitle);
        Assert.Equal(["aoberg@contoso.com"], plan.Mailbox.Aliases);
        Assert.True(plan.Mailbox.ArchiveEnabled);
    }

    [Fact]
    public void Taken_names_get_the_same_number_everywhere()
    {
        var existing = new[] { User("u1", "anna.berg@contoso.com", "annber"), User("u2", "anna.berg2@contoso.com", "xyz") };

        var plan = new OnboardingPlanner(existing).Plan(Template, new NewUserRequest("Anna", "Berg"), "pw");

        Assert.Equal("anna.berg3@contoso.com", plan.User.UserPrincipalName);
        Assert.Equal("anna.berg3@contoso.com", plan.User.Mail);
        Assert.Equal("annber3", plan.User.SamAccountName);
        Assert.Contains(plan.Warnings, w => w.Contains("number 3"));
    }

    [Fact]
    public void Sam_name_is_cut_to_twenty_characters_including_the_number()
    {
        var template = Template with { Naming = Template.Naming with { SamAccountName = "{first}{last}" } };
        var existing = new[] { User("u1", "x@contoso.com", "maximilianbergstrand") };

        var plan = new OnboardingPlanner(existing).Plan(template, new NewUserRequest("Maximilian", "Bergstrandsson"), "pw");

        Assert.Equal("maximilianbergstran2", plan.User.SamAccountName);
        Assert.Equal(OnboardingPlanner.SamMaxLength, plan.User.SamAccountName!.Length);
    }

    [Fact]
    public void Group_mail_counts_as_taken()
    {
        var group = new GroupSummary("g", "Sales", DirectorySource.EntraId, GroupType.Microsoft365, "sales.team@contoso.com", null, 0);

        var plan = new OnboardingPlanner([group]).Plan(Template, new NewUserRequest("Sales", "Team"), "pw");

        Assert.Equal("sales.team2@contoso.com", plan.User.Mail);
    }

    [Fact]
    public void Cloud_only_templates_have_no_sam_or_ou()
    {
        var template = Template with { Home = AccountHome.CloudOnly, OrganizationalUnit = null };

        var plan = new OnboardingPlanner([]).Plan(template, new NewUserRequest("Anna", "Berg"), "pw");

        Assert.True(plan.CanCreate, string.Join(" ", plan.Errors));
        Assert.Null(plan.User.SamAccountName);
        Assert.Null(plan.User.OrganizationalUnit);
        Assert.Equal(DirectorySource.EntraId, plan.User.Source);
        Assert.DoesNotContain(plan.Warnings, w => w.Contains("Entra Connect"));
    }

    [Fact]
    public void Typed_overrides_win_and_are_cleaned()
    {
        var plan = new OnboardingPlanner([]).Plan(Template, new NewUserRequest("Anna", "Berg", UserPrincipalNameOverride: "Anna.B@whatever.com", SamAccountNameOverride: "ab01"), "pw");

        Assert.Equal("anna.b@contoso.com", plan.User.UserPrincipalName);
        Assert.Equal("ab01", plan.User.SamAccountName);
    }

    [Fact]
    public void Missing_names_and_unknown_manager_are_errors()
    {
        var plan = new OnboardingPlanner([]).Plan(Template, new NewUserRequest(" ", "Berg", ManagerId: "nobody"), "pw");

        Assert.False(plan.CanCreate);
        Assert.Contains(plan.Errors, e => e.Contains("First name"));
        Assert.Contains(plan.Errors, e => e.Contains("manager"));
    }

    [Fact]
    public void Disabled_manager_is_a_warning()
    {
        var boss = User("boss", "boss@contoso.com", "boss", enabled: false);

        var plan = new OnboardingPlanner([boss]).Plan(Template, new NewUserRequest("Anna", "Berg", ManagerId: "boss"), "pw");

        Assert.True(plan.CanCreate);
        Assert.Equal("boss", plan.User.Manager);
        Assert.Contains(plan.Warnings, w => w.Contains("disabled"));
    }

    [Fact]
    public void Taken_alias_is_an_error()
    {
        var existing = new[] { User("u1", "aberg@contoso.com", "aberg") };

        var plan = new OnboardingPlanner(existing).Plan(Template, new NewUserRequest("Anna", "Berg"), "pw");

        Assert.Contains(plan.Errors, e => e.Contains("aberg@contoso.com"));
    }

    [Fact]
    public void Invalid_template_blocks_creation()
    {
        var template = Template with { OrganizationalUnit = null, Naming = Template.Naming with { Domain = "" } };

        var plan = new OnboardingPlanner([]).Plan(template, new NewUserRequest("Anna", "Berg"), "pw");

        Assert.Contains(plan.Errors, e => e.Contains("OU"));
        Assert.Contains(plan.Errors, e => e.Contains("domain"));
    }
}
