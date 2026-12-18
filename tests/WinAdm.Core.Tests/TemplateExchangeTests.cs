using WinAdm.Core.Onboarding;
using WinAdm.Demo;

namespace WinAdm.Core.Tests;

public sealed class TemplateExchangeTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "winadm-exchange-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_dir))
        {
            Directory.Delete(_dir, recursive: true);
        }
    }

    [Fact]
    public void Export_then_preview_of_same_templates_changes_nothing()
    {
        var json = TemplateExchange.Export(DemoTemplates.All, new DateTimeOffset(2026, 12, 18, 12, 0, 0, TimeSpan.Zero));

        Assert.Contains("\"format\": \"winadm-templates\"", json);
        Assert.Contains("\"version\": 1", json);
        Assert.Contains("\"exportedAt\": \"2026-12-18T12:00:00Z\"", json);

        var preview = TemplateExchange.Preview(json, DemoTemplates.All);
        Assert.Empty(preview.FileErrors);
        Assert.Equal(DemoTemplates.All.Count, preview.Items.Count);
        Assert.All(preview.Items, i => Assert.Equal(TemplateImportAction.Unchanged, i.Action));
        Assert.Equal(0, preview.ChangeCount);
    }

    [Fact]
    public void Export_is_sorted_by_name_and_stable()
    {
        var reversed = DemoTemplates.All.Reverse().ToList();
        Assert.Equal(TemplateExchange.Export(DemoTemplates.All), TemplateExchange.Export(reversed));
        var json = TemplateExchange.Export(DemoTemplates.All);
        Assert.True(json.IndexOf("Cloud-only contractor", StringComparison.Ordinal) < json.IndexOf("Sales staff", StringComparison.Ordinal));
    }

    [Fact]
    public void Preview_marks_new_changed_and_invalid_templates()
    {
        var changed = DemoTemplates.All[0] with { JobTitle = "Senior Account Manager" };
        var added = DemoTemplates.All[1] with { Id = "imported", Name = "Imported" };
        var invalid = DemoTemplates.All[2] with { Id = "broken", Name = "Broken", Naming = DemoTemplates.All[2].Naming with { Domain = "" } };
        var json = TemplateExchange.Export([changed, added, invalid]);

        var preview = TemplateExchange.Preview(json, DemoTemplates.All);

        Assert.Equal(TemplateImportAction.Replace, preview.Items.Single(i => i.Template.Id == changed.Id).Action);
        Assert.Equal(TemplateImportAction.Add, preview.Items.Single(i => i.Template.Id == "imported").Action);
        var skipped = preview.Items.Single(i => i.Template.Id == "broken");
        Assert.Equal(TemplateImportAction.Skip, skipped.Action);
        Assert.Contains(skipped.Errors, e => e.Contains("domain", StringComparison.OrdinalIgnoreCase));
        Assert.Equal(2, preview.ChangeCount);
        Assert.Equal("1 new, 1 updated, 1 skipped because of errors.", preview.Summary);
    }

    [Fact]
    public void Preview_warns_about_groups_and_licenses_missing_in_this_tenant()
    {
        var json = TemplateExchange.Export([DemoTemplates.All[0]]);

        var preview = TemplateExchange.Preview(json, [], new HashSet<string> { "grp-sales" }, new HashSet<string>());

        var item = Assert.Single(preview.Items);
        Assert.Equal(TemplateImportAction.Add, item.Action);
        Assert.Contains(item.Warnings, w => w.Contains("SG-VPN-Users", StringComparison.Ordinal));
        Assert.Contains(item.Warnings, w => w.Contains("Microsoft 365 E3", StringComparison.Ordinal));
        Assert.DoesNotContain(item.Warnings, w => w.Contains("SG-Sales", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_single_template_file_from_the_store_can_be_imported()
    {
        var store = new JsonTemplateStore(_dir);
        await store.SaveAsync(DemoTemplates.All[0]);
        var json = await File.ReadAllTextAsync(Path.Combine(_dir, "demo-sales.json"));

        var preview = TemplateExchange.Preview(json, []);

        Assert.Equal("demo-sales", Assert.Single(preview.Items).Template.Id);
    }

    [Theory]
    [InlineData("not json", "not valid JSON")]
    [InlineData("[]", "JSON object")]
    [InlineData("{\"format\":\"something-else\",\"templates\":[]}", "not WinAdm templates")]
    [InlineData("{\"format\":\"winadm-templates\",\"version\":99,\"templates\":[]}", "newer WinAdm")]
    [InlineData("{\"format\":\"winadm-templates\",\"version\":1,\"templates\":{}}", "must be a list")]
    public void Bad_files_are_reported_not_thrown(string json, string expected)
    {
        var preview = TemplateExchange.Preview(json, []);

        Assert.Empty(preview.Items);
        Assert.Contains(expected, Assert.Single(preview.FileErrors), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Duplicate_ids_in_one_file_are_skipped()
    {
        var json = TemplateExchange.Export([DemoTemplates.All[0], DemoTemplates.All[0] with { Name = "Other name" }]);

        var preview = TemplateExchange.Preview(json, []);

        Assert.Single(preview.Items, i => i.Action == TemplateImportAction.Add);
        Assert.Single(preview.Items, i => i.Action == TemplateImportAction.Skip && i.Errors.Any(e => e.Contains("more than one", StringComparison.Ordinal)));
    }

    [Fact]
    public void Hand_written_files_with_comments_and_missing_lists_import()
    {
        const string json = """
            {
              // Kept in git by the IT team
              "format": "winadm-templates",
              "version": 1,
              "templates": [
                { "id": "it", "name": "IT staff", "home": "CloudOnly", "naming": { "domain": "contoso.com" } },
              ]
            }
            """;

        var item = Assert.Single(TemplateExchange.Preview(json, []).Items);

        Assert.Equal(TemplateImportAction.Add, item.Action);
        Assert.Empty(item.Template.Groups);
        Assert.Empty(item.Template.Mailbox.AliasFormats);
        Assert.Equal("{first}.{last}", item.Template.Naming.UserPrincipalName);
    }

    [Fact]
    public async Task Apply_saves_only_new_and_changed_templates()
    {
        var store = new JsonTemplateStore(_dir);
        await DemoTemplates.SeedAsync(store);
        var changed = DemoTemplates.All[0] with { Office = "Malmö" };
        var json = TemplateExchange.Export([changed, DemoTemplates.All[1], DemoTemplates.All[2] with { Id = "copy", Name = "Copy" }]);

        var preview = TemplateExchange.Preview(json, await store.ListAsync());
        var saved = await TemplateExchange.ApplyAsync(preview, store);

        Assert.Equal(2, saved);
        var all = await store.ListAsync();
        Assert.Equal(4, all.Count);
        Assert.Equal("Malmö", all.Single(t => t.Id == "demo-sales").Office);
    }
}
