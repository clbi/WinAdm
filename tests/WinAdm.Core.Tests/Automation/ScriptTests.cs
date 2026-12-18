using WinAdm.Core.Abstractions;
using WinAdm.Core.Model;
using WinAdm.Core.Scripts;
using WinAdm.Demo;
using WinAdm.Presentation.ViewModels.Automation;

namespace WinAdm.Core.Tests.Automation;

public sealed class ScriptTests : TempFolderTest
{
    private static readonly ScriptContext Context = new("u1", "anna.berg@fabrikam.example", "Anna Berg", "anna.berg@fabrikam.example", "annber", ScriptTrigger.Offboarding);

    [Fact]
    public async Task Store_saves_lists_gets_and_deletes()
    {
        var store = new JsonScriptStore(Dir);
        Assert.Empty(await store.ListAsync());

        var b = CustomScript.CreateNew("B script");
        var a = CustomScript.CreateNew("A script") with { Content = "Write-Output 'å'", TimeoutSeconds = 30 };
        await store.SaveAsync(b);
        await store.SaveAsync(a);

        Assert.Equal(["A script", "B script"], (await store.ListAsync()).Select(s => s.Name));
        Assert.Equal(a, await store.GetAsync(a.Id));
        Assert.Null(await store.GetAsync("missing"));

        await store.DeleteAsync(b.Id);
        Assert.Single(await store.ListAsync());
        await Assert.ThrowsAsync<ArgumentException>(() => store.SaveAsync(a with { Id = "..\\evil" }));
    }

    [Fact]
    public void Validation_catches_missing_name_content_and_bad_timeout()
    {
        Assert.Empty(CustomScript.CreateNew("Ok").Validate());
        var errors = new CustomScript("x", " ", null, "", 0).Validate();
        Assert.Equal(3, errors.Count);
    }

    [Fact]
    public async Task Operation_previews_runs_and_reports_failure()
    {
        var host = new RecordingScriptHost();
        var script = CustomScript.CreateNew("Archive");
        var op = new RunScriptOperation(host, script, Context);

        var preview = await op.PreviewAsync();
        Assert.Equal(new PlannedChange(Context.UserPrincipalName, "Custom script", null, "Archive"), Assert.Single(preview));

        var ok = await op.ExecuteAsync();
        Assert.True(ok.Succeeded);
        Assert.Equal("ran Archive", op.LastRun!.Output);
        Assert.Same(Context, host.Runs.Single().Context);

        host.Result = _ => new ScriptRunResult(false, 1, "", "Access denied");
        var failed = await op.ExecuteAsync();
        Assert.False(failed.Succeeded);
        Assert.Contains("Access denied", failed.Error);
        Assert.Empty(failed.Applied);
        await Assert.ThrowsAsync<ScriptFailedException>(() => op.RunOrThrowAsync(CancellationToken.None));
    }

    [Fact]
    public void PowerShell_host_passes_values_as_environment_not_code()
    {
        var hostile = Context with { DisplayName = "Robert'); Remove-Item C:\\ -Recurse; $(\"x\")" };
        var text = PowerShellScriptHost.BuildScript(CustomScript.CreateNew("x") with { Content = "Write-Output $WinAdm.DisplayName" }, hostile);

        Assert.DoesNotContain("Remove-Item", text);
        Assert.Contains("DisplayName = $env:WINADM_DISPLAYNAME", text);
        Assert.EndsWith("Write-Output $WinAdm.DisplayName" + Environment.NewLine, text);

        var env = PowerShellScriptHost.EnvironmentFor(hostile);
        Assert.Equal(hostile.DisplayName, env["WINADM_DISPLAYNAME"]);
        Assert.Equal("Offboarding", env["WINADM_TRIGGER"]);
        Assert.Equal("annber", env["WINADM_SAMACCOUNTNAME"]);
        Assert.Contains("-NonInteractive", PowerShellScriptHost.Arguments("x.ps1"));
    }

    [Fact]
    public async Task PowerShell_host_runs_a_real_script_when_PowerShell_is_installed()
    {
        var host = new PowerShellScriptHost();
        if (!File.Exists(host.Executable))
        {
            return; // Not installed here (CI on Windows always has it).
        }

        var ok = await host.RunAsync(new CustomScript("1", "Echo", null, "Write-Output \"Hello $($WinAdm.DisplayName) $($WinAdm.Trigger)\""), Context);
        Assert.True(ok.Succeeded, ok.Error);
        Assert.Equal("Hello Anna Berg Offboarding", ok.Output);

        var thrown = await host.RunAsync(new CustomScript("2", "Throw", null, "throw 'nope'"), Context);
        Assert.False(thrown.Succeeded);
        Assert.Contains("nope", thrown.Error);

        var exit = await host.RunAsync(new CustomScript("3", "Exit", null, "exit 3"), Context);
        Assert.Equal(3, exit.ExitCode);

        var slow = await host.RunAsync(new CustomScript("4", "Slow", null, "Start-Sleep -Seconds 30", TimeoutSeconds: 1), Context);
        Assert.False(slow.Succeeded);
        Assert.Contains("Stopped after 1 seconds", slow.Error);
    }

    [Fact]
    public async Task Demo_host_never_runs_anything_and_can_simulate_failure()
    {
        var host = new DemoScriptHost(TimeSpan.Zero);
        var ok = await host.RunAsync(DemoScripts.All[0], Context);
        Assert.True(ok.Succeeded);
        Assert.Contains("Nothing was run", ok.Output);

        var failed = await host.RunAsync(new CustomScript("x", "Fails", null, "Write-Output 1\nthrow 'broken'"), Context);
        Assert.False(failed.Succeeded);
        Assert.Contains("throw 'broken'", failed.Error);
    }

    [Fact]
    public async Task Demo_scripts_seed_once_and_are_valid()
    {
        var store = new JsonScriptStore(Dir);
        await DemoScripts.SeedAsync(store);
        await store.DeleteAsync(DemoScripts.NotifyHrId);
        await DemoScripts.SeedAsync(store);

        Assert.Equal(DemoScripts.All.Count - 1, (await store.ListAsync()).Count);
        Assert.All(DemoScripts.All, s => Assert.Empty(s.Validate()));
    }

    [Fact]
    public async Task Library_view_model_creates_edits_saves_and_deletes()
    {
        var store = new JsonScriptStore(Dir);
        var vm = new ScriptsViewModel(store);
        await vm.LoadCommand.ExecuteAsync(null);
        Assert.False(vm.HasSelection);

        vm.NewCommand.Execute(null);
        Assert.True(vm.IsDirty);
        vm.Name = "Map drives";
        vm.Content = "net use";
        vm.Name = "";
        Assert.Contains(vm.Errors, e => e.Contains("name"));
        await vm.SaveCommand.ExecuteAsync(null);
        Assert.StartsWith("Not saved", vm.StatusText);

        vm.Name = "Map drives";
        await vm.SaveCommand.ExecuteAsync(null);
        Assert.False(vm.IsDirty);
        var saved = Assert.Single(await store.ListAsync());
        Assert.Equal(("Map drives", "net use"), (saved.Name, saved.Content));
        Assert.Equal("Map drives", vm.Name);

        await vm.DeleteCommand.ExecuteAsync(null);
        Assert.Empty(await store.ListAsync());
        Assert.Empty(vm.Scripts);
    }
}
