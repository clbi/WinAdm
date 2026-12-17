using WinAdm.Core.Onboarding;

namespace WinAdm.Core.Tests;

public sealed class JsonTemplateStoreTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "winadm-tests-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_dir))
        {
            Directory.Delete(_dir, recursive: true);
        }
    }

    [Fact]
    public async Task Missing_folder_means_no_templates() =>
        Assert.Empty(await new JsonTemplateStore(_dir).ListAsync());

    [Fact]
    public async Task Templates_round_trip()
    {
        var store = new JsonTemplateStore(_dir);
        var template = OnboardingTemplate.CreateNew("Sales", "contoso.com") with
        {
            Description = "Sales staff in Stockholm",
            OrganizationalUnit = "OU=Sales,DC=corp,DC=contoso,DC=com",
            Groups = [new TemplateGroup("g1", "SG-Sales")],
            Licenses = [new TemplateLicense("sku", "E3")],
            Mailbox = new TemplateMailbox(["{f}{last}@contoso.com"], "sv-SE", null, true),
        };

        await store.SaveAsync(template);
        var loaded = Assert.Single(await new JsonTemplateStore(_dir).ListAsync());

        Assert.Equal(template.Name, loaded.Name);
        Assert.Equal(template.Naming, loaded.Naming);
        Assert.Equal(template.Groups, loaded.Groups);
        Assert.Equal(template.Licenses, loaded.Licenses);
        Assert.Equal(template.Mailbox.AliasFormats, loaded.Mailbox.AliasFormats);
        Assert.True(loaded.Mailbox.ArchiveEnabled);
        Assert.Contains("\"home\": \"ActiveDirectory\"", await File.ReadAllTextAsync(Path.Combine(_dir, template.Id + ".json")));
    }

    [Fact]
    public async Task Save_replaces_and_delete_removes()
    {
        var store = new JsonTemplateStore(_dir);
        var template = OnboardingTemplate.CreateNew("Sales", "contoso.com");
        await store.SaveAsync(template);
        await store.SaveAsync(template with { Name = "Sales (new)" });

        Assert.Equal("Sales (new)", Assert.Single(await store.ListAsync()).Name);

        await store.DeleteAsync(template.Id);
        Assert.Empty(await store.ListAsync());
    }

    [Fact]
    public async Task Hand_written_file_with_missing_lists_loads()
    {
        Directory.CreateDirectory(_dir);
        await File.WriteAllTextAsync(Path.Combine(_dir, "min.json"), """{ "id": "min", "name": "Minimal", "home": "CloudOnly" }""");

        var loaded = Assert.Single(await new JsonTemplateStore(_dir).ListAsync());

        Assert.Empty(loaded.Groups);
        Assert.Equal(NamingRules.Default, loaded.Naming);
    }

    [Fact]
    public async Task Ids_cannot_escape_the_folder() =>
        await Assert.ThrowsAsync<ArgumentException>(() => new JsonTemplateStore(_dir).DeleteAsync("../evil"));
}
