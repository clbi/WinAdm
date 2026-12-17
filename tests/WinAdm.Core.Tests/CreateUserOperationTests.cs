using WinAdm.Core.Abstractions;
using WinAdm.Core.Onboarding;
using WinAdm.Demo;

namespace WinAdm.Core.Tests;

public class CreateUserOperationTests
{
    private static readonly Session Session = new("admin@contoso.com", "Admin", "Contoso", null, ConnectionMode.Demo);

    private static OnboardingPlan Plan() => new OnboardingPlanner([]).Plan(
        OnboardingTemplate.CreateNew("Sales", "contoso.com") with
        {
            OrganizationalUnit = "OU=Sales,DC=corp,DC=contoso,DC=com",
            Groups = [new TemplateGroup("g1", "SG-Sales"), new TemplateGroup("g2", "Sales Team")],
            Licenses = [new TemplateLicense("sku-e3", "Microsoft 365 E3")],
            Mailbox = new TemplateMailbox(["{f}{last}@contoso.com"]),
        },
        new NewUserRequest("Anna", "Berg"),
        "S3cret!pw");

    [Fact]
    public async Task Preview_lists_every_step_without_writing()
    {
        var writer = new RecordingWriter();
        var preview = await new CreateUserOperation(Plan(), writer).PreviewAsync();

        Assert.Empty(writer.Calls);
        Assert.Contains(preview, c => c.What == "User principal name" && c.After == "anna.berg@contoso.com");
        Assert.Equal(2, preview.Count(c => c.What == "Add to group"));
        Assert.Contains(preview, c => c.What == "Assign license" && c.After == "Microsoft 365 E3");
        Assert.Contains(preview, c => c.What == "Mailbox alias" && c.After == "aberg@contoso.com");
        Assert.DoesNotContain(preview, c => c.After?.Contains("S3cret") == true);
    }

    [Fact]
    public async Task Execute_creates_account_then_groups_licenses_and_mailbox()
    {
        var writer = new RecordingWriter();
        var operation = new CreateUserOperation(Plan(), writer);
        var log = new InMemoryAuditLog();

        var result = await new OperationRunner(log, TimeProvider.System).RunAsync(operation, Session);

        Assert.True(result.Succeeded, result.Error);
        Assert.Equal(
            ["create anna.berg@contoso.com", "group g1 new-id", "group g2 new-id", "license sku-e3 new-id", "mailbox new-id aberg@contoso.com"],
            writer.Calls);
        Assert.Equal("new-id", operation.CreatedUserId);
        Assert.Equal("S3cret!pw", writer.Created!.InitialPassword);
        Assert.Equal((await operation.PreviewAsync()).Count, result.Applied.Count);

        var entry = Assert.Single(await log.ReadAsync());
        Assert.DoesNotContain(entry.Changes, c => c.After?.Contains("S3cret") == true);
    }

    [Fact]
    public async Task Failure_midway_reports_what_was_done()
    {
        var writer = new RecordingWriter { FailOn = "license" };

        var result = await new CreateUserOperation(Plan(), writer).ExecuteAsync();

        Assert.False(result.Succeeded);
        Assert.Contains("Assign license Microsoft 365 E3 failed", result.Error);
        Assert.Contains(result.Applied, c => c.What == "Add to group");
        Assert.DoesNotContain(result.Applied, c => c.What == "Assign license");
        Assert.DoesNotContain(writer.Calls, c => c.StartsWith("mailbox", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Invalid_plan_writes_nothing()
    {
        var plan = new OnboardingPlanner([]).Plan(OnboardingTemplate.CreateNew("Broken", ""), new NewUserRequest("Anna", "Berg"), "pw");
        var writer = new RecordingWriter();

        var result = await new CreateUserOperation(plan, writer).ExecuteAsync();

        Assert.False(result.Succeeded);
        Assert.Empty(writer.Calls);
    }

    [Fact]
    public async Task Cannot_run_twice()
    {
        var operation = new CreateUserOperation(Plan(), new RecordingWriter());
        await operation.ExecuteAsync();

        var second = await operation.ExecuteAsync();

        Assert.False(second.Succeeded);
    }
}
