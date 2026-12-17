using WinAdm.Core.Abstractions;
using WinAdm.Core.Model;
using WinAdm.Core.Onboarding;
using WinAdm.Demo;
using WinAdm.Presentation.ViewModels.Onboarding;

namespace WinAdm.Core.Tests;

public sealed class OnboardingViewModelTests : IDisposable
{
    private static readonly Session Session = new($"admin@{DemoData.Domain}", "Admin", DemoData.TenantName, DemoData.ForestName, ConnectionMode.Demo);

    private readonly string _dir = Path.Combine(Path.GetTempPath(), "winadm-tests-" + Guid.NewGuid().ToString("N"));
    private readonly DemoData _data = new();
    private readonly InMemoryAuditLog _log = new();

    public void Dispose()
    {
        if (Directory.Exists(_dir))
        {
            Directory.Delete(_dir, recursive: true);
        }
    }

    private async Task<NewUserWizardViewModel> Wizard(string templateId = "demo-sales")
    {
        var store = new JsonTemplateStore(_dir);
        await DemoTemplates.SeedAsync(store);
        var wizard = new NewUserWizardViewModel(
            store,
            new DemoDirectoryProvider(_data, TimeSpan.Zero),
            new DemoDirectoryWriter(_data, TimeProvider.System),
            new OperationRunner(_log, TimeProvider.System),
            Session,
            () => "Demo!Passw0rd#1");
        await wizard.LoadCommand.ExecuteAsync(null);
        wizard.SelectedTemplate = wizard.Templates.Single(t => t.Id == templateId);
        return wizard;
    }

    [Fact]
    public async Task Demo_templates_are_valid()
    {
        foreach (var template in DemoTemplates.All)
        {
            Assert.Empty(template.Validate());
        }

        var known = _data.Groups.Select(g => g.Id).ToHashSet();
        Assert.All(DemoTemplates.All.SelectMany(t => t.Groups), g => Assert.Contains(g.Id, known));
        var ous = await new DemoOnboardingCatalog(_data).ListOrganizationalUnitsAsync();
        Assert.All(DemoTemplates.All.Where(t => t.OrganizationalUnit is not null), t => Assert.Contains(t.OrganizationalUnit, ous));
        var skus = DemoData.AvailableLicenses.Select(l => l.SkuId).ToHashSet();
        Assert.All(DemoTemplates.All.SelectMany(t => t.Licenses), l => Assert.Contains(l.SkuId, skus));
    }

    [Fact]
    public async Task Wizard_walks_from_template_to_created_user()
    {
        var wizard = await Wizard();
        string? createdId = null;
        wizard.UserCreated += (_, id) => createdId = id;

        Assert.True(wizard.NextCommand.CanExecute(null));
        await wizard.NextCommand.ExecuteAsync(null);
        Assert.Equal(WizardStep.EnterDetails, wizard.Step);
        Assert.False(wizard.NextCommand.CanExecute(null));
        Assert.Equal("Sales", wizard.Department);

        wizard.FirstName = "Märta";
        wizard.LastName = "Sjöström";
        Assert.Equal("marta.sjostrom@fabrikam.example", wizard.ResolvedUpn);
        Assert.Equal("marsjo", wizard.ResolvedSam);
        Assert.True(wizard.NextCommand.CanExecute(null), string.Join(" ", wizard.Errors));

        await wizard.NextCommand.ExecuteAsync(null);
        Assert.Equal(WizardStep.Review, wizard.Step);
        Assert.Contains(wizard.Changes, c => c.What == "Add to group" && c.After == "SG-VPN-Users");

        await wizard.NextCommand.ExecuteAsync(null);
        Assert.Equal(WizardStep.Done, wizard.Step);
        Assert.True(wizard.Succeeded, wizard.ResultText);
        Assert.Equal("Demo!Passw0rd#1", wizard.InitialPassword);
        Assert.NotNull(createdId);

        var details = _data.GetDetails(createdId!)!;
        Assert.Equal("Märta Sjöström", details.Summary.DisplayName);
        Assert.Equal("marta.sjostrom@fabrikam.example", details.Summary.Mail);
        Assert.Contains(details.Groups, g => g.Id == "grp-vpn");
        Assert.Contains(details.Licenses, l => l.Name == "Microsoft 365 E3");
        Assert.Contains("smtp:msjostrom@fabrikam.example", details.Mailbox!.Aliases);

        var entry = Assert.Single(await _log.ReadAsync());
        Assert.True(entry.Succeeded);
        Assert.DoesNotContain(entry.Changes, c => c.After?.Contains("Passw0rd") == true);
    }

    [Fact]
    public async Task Create_another_sees_the_user_just_created()
    {
        var wizard = await Wizard();
        await wizard.NextCommand.ExecuteAsync(null);
        wizard.FirstName = "Kim";
        wizard.LastName = "Ek";
        await wizard.NextCommand.ExecuteAsync(null);
        await wizard.NextCommand.ExecuteAsync(null);

        wizard.CreateAnotherCommand.Execute(null);
        wizard.FirstName = "Kim";
        wizard.LastName = "Ek";

        Assert.Equal(WizardStep.EnterDetails, wizard.Step);
        Assert.Equal("kim.ek2@fabrikam.example", wizard.ResolvedUpn);
        Assert.Equal("kimek2", wizard.ResolvedSam);
    }

    [Fact]
    public async Task Cloud_only_template_hides_sam()
    {
        var wizard = await Wizard("demo-contractor");
        await wizard.NextCommand.ExecuteAsync(null);
        wizard.FirstName = "Robin";
        wizard.LastName = "Lee";

        Assert.False(wizard.HasSam);
        Assert.Equal("Robin Lee (ext.)", wizard.ResolvedDisplayName);
        Assert.Equal("ext.robin.lee@fabrikam.example", wizard.ResolvedUpn);
    }

    [Fact]
    public async Task Errors_wait_until_a_name_is_typed()
    {
        var wizard = await Wizard();
        await wizard.NextCommand.ExecuteAsync(null);

        Assert.Empty(wizard.Errors);
        wizard.FirstName = "Kim";
        Assert.Contains(wizard.Errors, e => e.Contains("Last name"));
    }

    [Fact]
    public async Task Template_editor_saves_and_shows_example()
    {
        var store = new JsonTemplateStore(_dir);
        var vm = new TemplatesViewModel(store, new DemoOnboardingCatalog(_data), new DemoDirectoryProvider(_data, TimeSpan.Zero));
        await vm.LoadCommand.ExecuteAsync(null);
        Assert.Empty(vm.Templates);

        vm.NewCommand.Execute(null);
        var editor = vm.Editor!;
        editor.Name = "Finance";
        editor.OrganizationalUnit = vm.OrganizationalUnits.First(o => o.Contains("Finance"));
        editor.UpnFormat = "{f}.{last}";
        editor.Groups.First(g => g.Id == "grp-finance").IsSelected = true;
        editor.Licenses.First(l => l.Name.Contains("E3")).IsSelected = true;
        editor.AliasFormats = "{first}@fabrikam.example";

        Assert.Contains("UPN: a.oberg@fabrikam.example", editor.NamingExample);
        Assert.Contains("Alias: asa@fabrikam.example", editor.NamingExample);
        Assert.Empty(editor.Errors);
        Assert.True(editor.IsDirty);

        await vm.SaveCommand.ExecuteAsync(null);
        Assert.False(vm.Editor!.IsDirty);

        var saved = Assert.Single(await store.ListAsync());
        Assert.Equal("Finance", saved.Name);
        Assert.Equal([new TemplateGroup("grp-finance", "SG-Finance")], saved.Groups);
        Assert.Equal(["{first}@fabrikam.example"], saved.Mailbox.AliasFormats);
    }

    [Fact]
    public async Task Template_editor_refuses_invalid_and_keeps_missing_groups()
    {
        var store = new JsonTemplateStore(_dir);
        await store.SaveAsync(DemoTemplates.All[0] with { Groups = [new TemplateGroup("gone", "SG-Gone")] });
        var vm = new TemplatesViewModel(store, new DemoOnboardingCatalog(_data), new DemoDirectoryProvider(_data, TimeSpan.Zero));
        await vm.LoadCommand.ExecuteAsync(null);

        var missing = vm.Editor!.Groups.First();
        Assert.Equal("gone", missing.Id);
        Assert.True(missing.IsSelected);

        vm.Editor.UpnFormat = "{nope}";
        await vm.SaveCommand.ExecuteAsync(null);
        Assert.StartsWith("Not saved", vm.StatusText);
        Assert.Equal("{first}.{last}", Assert.Single(await store.ListAsync()).Naming.UserPrincipalName);
    }

    [Fact]
    public async Task Duplicate_and_delete()
    {
        var store = new JsonTemplateStore(_dir);
        await DemoTemplates.SeedAsync(store);
        var vm = new TemplatesViewModel(store, new DemoOnboardingCatalog(_data), new DemoDirectoryProvider(_data, TimeSpan.Zero));
        await vm.LoadCommand.ExecuteAsync(null);

        vm.SelectedTemplate = vm.Templates.Single(t => t.Id == "demo-sales");
        vm.DuplicateCommand.Execute(null);
        await vm.SaveCommand.ExecuteAsync(null);
        Assert.Equal(4, (await store.ListAsync()).Count);
        Assert.Contains(await store.ListAsync(), t => t.Name == "Sales staff (copy)" && t.Groups.Count == 4);

        await vm.DeleteCommand.ExecuteAsync(null);
        Assert.Equal(3, (await store.ListAsync()).Count);
    }
}
