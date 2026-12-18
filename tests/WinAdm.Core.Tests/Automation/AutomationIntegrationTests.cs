using WinAdm.Core.Abstractions;
using WinAdm.Core.Offboarding;
using WinAdm.Core.Onboarding;
using WinAdm.Core.Scheduling;
using WinAdm.Core.Scripts;
using WinAdm.Core.Tests.Offboarding;
using WinAdm.Demo;
using WinAdm.Presentation.ViewModels;
using WinAdm.Presentation.ViewModels.Onboarding;

namespace WinAdm.Core.Tests.Automation;

/// <summary>Scripts as steps in offboarding and onboarding, and delayed license removal.</summary>
public sealed class AutomationIntegrationTests : TempFolderTest
{
    private static readonly CustomScript Archive = new("archive", "Archive home folder", "Moves it", "Write-Output done");
    private static readonly CustomScript Notify = new("notify", "Notify HR", null, "Write-Output hr");

    [Fact]
    public void Planner_adds_scripts_last_in_order_or_skips_them_without_a_host()
    {
        var user = TestUsers.Hybrid();
        var options = new OffboardingOptions { Scripts = [Archive, Notify], LeaversOu = TestUsers.LeaversOu };

        var plan = new OffboardingPlanner(new FakeDirectoryWriter(), new RecordingScriptHost()).Plan(user, options);
        Assert.Equal(
            [OffboardingStepKind.MoveToLeaversOu, OffboardingStepKind.RunScript, OffboardingStepKind.RunScript],
            plan.Steps.TakeLast(3).Select(s => s.Kind));
        Assert.Equal("Run script: Notify HR", plan.Steps[^1].Title);

        var noHost = new OffboardingPlanner(new FakeDirectoryWriter()).Plan(user, options);
        Assert.DoesNotContain(noHost.Steps, s => s.Kind == OffboardingStepKind.RunScript);
        Assert.Equal(2, noHost.Skipped.Count(s => s.Kind == OffboardingStepKind.RunScript));
    }

    [Fact]
    public async Task A_failing_script_fails_its_step_only()
    {
        var host = new RecordingScriptHost { Result = s => s.Id == "archive" ? new ScriptRunResult(false, 1, "", "Share not found") : new ScriptRunResult(true, 0, "ok") };
        var plan = new OffboardingPlanner(new FakeDirectoryWriter(), host).Plan(TestUsers.Hybrid(), new OffboardingOptions { Scripts = [Archive, Notify] });
        var log = new InMemoryAuditLog();

        var outcomes = await new OffboardingExecutor(new OperationRunner(log, TimeProvider.System)).RunAsync(plan, Session);

        var archive = outcomes.Single(o => o.Step.Title == "Run script: Archive home folder");
        Assert.Equal(StepStatus.Failed, archive.Status);
        Assert.Contains("Share not found", archive.Error);
        Assert.Equal(StepStatus.Succeeded, outcomes[^1].Status);
        Assert.All(host.Runs, r => Assert.Equal(ScriptTrigger.Offboarding, r.Context.Trigger));
    }

    [Fact]
    public async Task Offboarding_wizard_offers_scripts_and_can_delay_license_removal()
    {
        var clock = new ManualClock(new DateTimeOffset(2027, 3, 1, 12, 0, 0, TimeSpan.Zero));
        var scripts = new JsonScriptStore(Path.Combine(Dir, "scripts"));
        await scripts.SaveAsync(Archive);
        var schedule = new JsonScheduleStore(Path.Combine(Dir, "schedule.json"));
        var writer = new FakeDirectoryWriter();
        var host = new RecordingScriptHost();
        var log = new InMemoryAuditLog();
        var factory = new OffboardingViewModelFactory(writer, new OperationRunner(log, clock), new OffboardingDefaults(TestUsers.LeaversOu), scripts, host, schedule, clock);

        var vm = await factory.CreateAsync(TestUsers.Hybrid(), Session);
        Assert.True(vm.HasScripts);
        Assert.True(vm.CanDelayLicenseRemoval);
        vm.GrantMailboxAccess = false;
        vm.Scripts.Single().IsSelected = true;
        vm.DelayLicenseRemoval = true;
        vm.LicenseRemovalDelayDays = 0;
        Assert.Contains(vm.ValidationErrors, e => e.Contains("365"));
        vm.LicenseRemovalDelayDays = 30;

        vm.ReviewCommand.Execute(null);
        Assert.DoesNotContain(vm.Steps, s => s.Title.StartsWith("Remove licenses", StringComparison.Ordinal));
        Assert.Equal("Run script: Archive home folder", vm.Steps[^1].Title);
        Assert.Contains(vm.SkippedSteps, s => s.StartsWith("Remove licenses: scheduled for", StringComparison.Ordinal));

        vm.Confirmed = true;
        await vm.RunCommand.ExecuteAsync(null);

        Assert.True(vm.Succeeded);
        Assert.DoesNotContain(writer.Calls, c => c.StartsWith("RemoveLicense", StringComparison.Ordinal));
        Assert.Single(host.Runs);
        var pending = Assert.Single(await schedule.ListAsync());
        Assert.Equal((ScheduledActionKind.RemoveLicenses, clock.Now.AddDays(30)), (pending.Kind, pending.DueAt));
        Assert.Contains("Licenses will be removed on", vm.ResultSummary);
        Assert.Contains(await log.ReadAsync(), e => e.Operation == "Schedule: Remove all licenses");
    }

    [Fact]
    public async Task Wizard_runs_template_scripts_after_creating_the_user()
    {
        var data = new DemoData();
        var log = new InMemoryAuditLog();
        var templates = new JsonTemplateStore(Path.Combine(Dir, "templates"));
        await DemoTemplates.SeedAsync(templates);
        var scripts = new JsonScriptStore(Path.Combine(Dir, "scripts"));
        await DemoScripts.SeedAsync(scripts);
        var wizard = new NewUserWizardViewModel(
            templates,
            new DemoDirectoryProvider(data, TimeSpan.Zero),
            new DemoDirectoryWriter(data, TimeProvider.System),
            new OperationRunner(log, TimeProvider.System),
            Session,
            () => "Demo!Passw0rd#1",
            scripts,
            new DemoScriptHost(TimeSpan.Zero));
        await wizard.LoadCommand.ExecuteAsync(null);
        wizard.SelectedTemplate = wizard.Templates.Single(t => t.Id == "demo-sales");
        await wizard.NextCommand.ExecuteAsync(null);
        wizard.FirstName = "Nils";
        wizard.LastName = "Holm";
        await wizard.NextCommand.ExecuteAsync(null);
        Assert.Contains(wizard.Changes, c => c is { What: "Custom script", After: "Create home folder" });

        await wizard.NextCommand.ExecuteAsync(null);

        Assert.True(wizard.Succeeded);
        var line = Assert.Single(wizard.ScriptResults);
        Assert.StartsWith("Create home folder: Demo:", line);
        Assert.EndsWith("1 script ran.", wizard.ResultText);
        Assert.Contains(await log.ReadAsync(), e => e.Operation == "Run script: Create home folder" && e.Succeeded);
    }

    [Fact]
    public async Task Template_editor_keeps_selected_and_missing_scripts()
    {
        var template = OnboardingTemplate.CreateNew("T", "x.example") with { Scripts = [new("archive", "Archive home folder"), new("gone", "Old script")] };
        var editor = new TemplateEditorViewModel(template, [], [], [Archive, Notify]);

        Assert.Equal(3, editor.Scripts.Count);
        Assert.Equal("Old script", editor.Scripts[0].Name);
        editor.Scripts.Single(s => s.Id == "notify").IsSelected = true;
        Assert.True(editor.IsDirty);
        Assert.Equal(["gone", "archive", "notify"], editor.ToTemplate().ScriptSteps.Select(s => s.Id));

        var store = new JsonTemplateStore(Path.Combine(Dir, "t"));
        await store.SaveAsync(editor.ToTemplate());
        Assert.Equal(3, (await store.ListAsync()).Single().ScriptSteps.Count);
        Assert.DoesNotContain("scriptSteps", File.ReadAllText(Directory.GetFiles(store.Directory).Single()));
    }
}
