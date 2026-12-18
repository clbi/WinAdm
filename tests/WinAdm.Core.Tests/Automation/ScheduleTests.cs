using WinAdm.Core.Abstractions;
using WinAdm.Core.Model;
using WinAdm.Core.Scheduling;
using WinAdm.Core.Scripts;
using WinAdm.Demo;
using WinAdm.Presentation.ViewModels.Automation;

namespace WinAdm.Core.Tests.Automation;

public sealed class ScheduleTests : TempFolderTest
{
    private static readonly DateTimeOffset Start = new(2027, 1, 10, 9, 0, 0, TimeSpan.Zero);

    private readonly DemoData _data = new();
    private readonly InMemoryAuditLog _log = new();
    private readonly ManualClock _clock = new(Start);
    private readonly RecordingScriptHost _host = new();

    private JsonScheduleStore Store => new(Path.Combine(Dir, "schedule.json"));

    private JsonScriptStore Scripts => new(Path.Combine(Dir, "scripts"));

    private ScheduledActionRunner Runner(JsonScheduleStore store) => new(
        store,
        new DemoDirectoryProvider(_data, TimeSpan.Zero),
        new DemoDirectoryWriter(_data, _clock),
        new OperationRunner(_log, _clock),
        _clock,
        Scripts,
        _host);

    private UserDetails LicensedUser() => _data.Users
        .Select(u => _data.GetDetails(u.Id)!)
        .First(d => d.Summary.Enabled && d.Licenses.Count > 0 && d.Groups.Count > 0);

    private ScheduledAction Action(UserDetails user, ScheduledActionKind kind, TimeSpan inFuture, string? scriptId = null) => new(
        Guid.NewGuid().ToString("N"), kind, user.Summary.Id, user.Summary.UserPrincipalName, user.Summary.DisplayName,
        _clock.Now + inFuture, _clock.Now, Session.AdminUpn, scriptId, scriptId is null ? null : "Script");

    [Fact]
    public async Task Store_keeps_actions_sorted_and_replaces_by_id()
    {
        var store = Store;
        var user = LicensedUser();
        var later = Action(user, ScheduledActionKind.DisableAccount, TimeSpan.FromDays(2));
        var sooner = Action(user, ScheduledActionKind.RemoveLicenses, TimeSpan.FromDays(1));
        await store.SaveAsync(later);
        await store.SaveAsync(sooner);
        await store.SaveAsync(later with { Note = "changed" });

        var all = await new JsonScheduleStore(store.Path).ListAsync();
        Assert.Equal([sooner.Id, later.Id], all.Select(a => a.Id));
        Assert.Equal("changed", all[1].Note);
    }

    [Fact]
    public async Task Only_due_actions_run_and_each_is_audited_as_scheduled()
    {
        var store = Store;
        var user = LicensedUser();
        var disable = Action(user, ScheduledActionKind.DisableAccount, TimeSpan.FromDays(1));
        var licenses = Action(user, ScheduledActionKind.RemoveLicenses, TimeSpan.FromDays(30));
        await store.SaveAsync(disable);
        await store.SaveAsync(licenses);
        var runner = Runner(store);

        Assert.Empty(await runner.RunDueAsync(Session));

        _clock.Now += TimeSpan.FromDays(1);
        var first = Assert.Single(await runner.RunDueAsync(Session));
        Assert.Equal((disable.Id, ScheduledActionStatus.Succeeded), (first.Id, first.Status));
        Assert.False(_data.GetDetails(user.Summary.Id)!.Summary.Enabled);
        Assert.NotEmpty(_data.GetDetails(user.Summary.Id)!.Licenses);

        _clock.Now += TimeSpan.FromDays(40);
        var second = Assert.Single(await runner.RunDueAsync(Session));
        Assert.Equal(licenses.Id, second.Id);
        Assert.Empty(_data.GetDetails(user.Summary.Id)!.Licenses);
        Assert.NotEmpty(_data.GetDetails(user.Summary.Id)!.Groups);

        Assert.Empty(await runner.RunDueAsync(Session));
        var entries = await _log.ReadAsync();
        Assert.Equal(["Scheduled: Remove all licenses", "Scheduled: Disable account"], entries.Select(e => e.Operation));
        Assert.All(await store.ListAsync(), a => Assert.Equal(ScheduledActionStatus.Succeeded, a.Status));
    }

    [Fact]
    public async Task Remove_groups_and_enable_work_and_a_no_op_still_succeeds()
    {
        var store = Store;
        var user = LicensedUser();
        await store.SaveAsync(Action(user, ScheduledActionKind.RemoveGroups, TimeSpan.FromMinutes(1)));
        await store.SaveAsync(Action(user, ScheduledActionKind.EnableAccount, TimeSpan.FromMinutes(2)));
        _clock.Now += TimeSpan.FromHours(1);

        var done = await Runner(store).RunDueAsync(Session);

        Assert.All(done, a => Assert.Equal(ScheduledActionStatus.Succeeded, a.Status));
        Assert.Empty(_data.GetDetails(user.Summary.Id)!.Groups);
        Assert.Equal("Nothing to change", done[1].Result);
    }

    [Fact]
    public async Task Scripts_run_with_the_user_and_missing_things_fail_cleanly()
    {
        var store = Store;
        var user = LicensedUser();
        var script = CustomScript.CreateNew("Archive");
        await Scripts.SaveAsync(script);
        var run = Action(user, ScheduledActionKind.RunScript, TimeSpan.FromMinutes(1), script.Id);
        var deleted = Action(user, ScheduledActionKind.RunScript, TimeSpan.FromMinutes(2), "gone");
        var ghost = Action(user, ScheduledActionKind.DisableAccount, TimeSpan.FromMinutes(3)) with { UserId = "nobody", UserPrincipalName = "nobody@x" };
        foreach (var a in new[] { run, deleted, ghost })
        {
            await store.SaveAsync(a);
        }

        _clock.Now += TimeSpan.FromHours(1);
        var done = await Runner(store).RunDueAsync(Session);

        Assert.Equal([ScheduledActionStatus.Succeeded, ScheduledActionStatus.Failed, ScheduledActionStatus.Failed], done.Select(a => a.Status));
        Assert.Equal("ran Archive", done[0].Result);
        var (_, context) = Assert.Single(_host.Runs);
        Assert.Equal((user.Summary.UserPrincipalName, ScriptTrigger.Scheduled), (context.UserPrincipalName, context.Trigger));
        Assert.Contains("deleted", done[1].Result);
        Assert.Contains("no longer exists", done[2].Result);
        Assert.Equal(3, (await _log.ReadAsync()).Count);
    }

    [Fact]
    public async Task Run_now_runs_early_and_cancel_keeps_history()
    {
        var store = Store;
        var user = LicensedUser();
        var early = Action(user, ScheduledActionKind.RevokeSessions, TimeSpan.FromDays(5));
        var cancelled = Action(user, ScheduledActionKind.DisableAccount, TimeSpan.FromDays(5));
        await store.SaveAsync(early);
        await store.SaveAsync(cancelled);
        var runner = Runner(store);

        Assert.Equal(ScheduledActionStatus.Succeeded, (await runner.RunNowAsync(early, Session)).Status);
        var cancel = new CancelScheduledActionOperation(store, cancelled, _clock);
        Assert.Single(await cancel.PreviewAsync());
        Assert.True((await new OperationRunner(_log, _clock).RunAsync(cancel, Session)).Succeeded);
        Assert.False((await cancel.ExecuteAsync()).Succeeded);

        _clock.Now += TimeSpan.FromDays(10);
        Assert.Empty(await runner.RunDueAsync(Session));
        Assert.True(_data.GetDetails(user.Summary.Id)!.Summary.Enabled);
        Assert.Equal(
            [ScheduledActionStatus.Succeeded, ScheduledActionStatus.Cancelled],
            (await store.ListAsync()).OrderBy(a => a.Id == cancelled.Id).Select(a => a.Status));
    }

    [Fact]
    public async Task Schedule_dialog_validates_converts_local_time_and_audits()
    {
        var stockholm = TimeZoneInfo.CreateCustomTimeZone("Test+1", TimeSpan.FromHours(1), "Test+1", "Test+1");
        var clock = new ManualClock(Start, stockholm);
        var store = Store;
        var user = LicensedUser();
        await Scripts.SaveAsync(CustomScript.CreateNew("Archive"));
        var factory = new ScheduleActionViewModelFactory(store, new OperationRunner(_log, clock), clock, Scripts, _host);
        var vm = await factory.CreateAsync(user, Session);

        Assert.Equal(ScheduledActionKind.DisableAccount, vm.SelectedKind!.Kind);
        Assert.Contains(vm.Kinds, k => k.Kind == ScheduledActionKind.RunScript);
        Assert.True(vm.SaveCommand.CanExecute(null));

        vm.DueDate = new DateTime(2027, 1, 9);
        Assert.Contains(vm.ValidationErrors, e => e.Contains("future"));
        vm.DueTime = "25:00";
        Assert.Contains(vm.ValidationErrors, e => e.Contains("HH:mm"));
        Assert.False(vm.SaveCommand.CanExecute(null));

        vm.InDaysCommand.Execute("30");
        vm.DueTime = "8:30";
        vm.SelectedKind = vm.Kinds.Single(k => k.Kind == ScheduledActionKind.RemoveLicenses);
        Assert.Empty(vm.ValidationErrors);
        await vm.SaveCommand.ExecuteAsync(null);

        var saved = Assert.Single(await store.ListAsync());
        Assert.Equal(new DateTimeOffset(2027, 2, 9, 7, 30, 0, TimeSpan.Zero), saved.DueAt);
        Assert.Equal(ScheduledActionKind.RemoveLicenses, saved.Kind);
        Assert.True(vm.IsSaved);
        Assert.False(vm.SaveCommand.CanExecute(null));
        var entry = Assert.Single(await _log.ReadAsync());
        Assert.Equal("Schedule: Remove all licenses", entry.Operation);
    }

    [Fact]
    public async Task List_shows_pending_or_all_and_cancels_through_the_dialog()
    {
        var store = Store;
        var user = LicensedUser();
        await store.SaveAsync(Action(user, ScheduledActionKind.DisableAccount, TimeSpan.FromDays(1)));
        await store.SaveAsync(Action(user, ScheduledActionKind.RemoveLicenses, TimeSpan.FromDays(2)) with { Status = ScheduledActionStatus.Succeeded });
        var dialogs = new ScriptedDialogs(confirm: true);
        var vm = new ScheduledActionsViewModel(store, Runner(store), new OperationRunner(_log, _clock), dialogs);

        await vm.LoadAsync();
        var item = Assert.Single(vm.Items);
        Assert.Equal("Scheduled", item.StatusText);
        Assert.False(vm.CancelCommand.CanExecute(item));

        vm.ShowFinished = true;
        Assert.Equal(2, vm.Items.Count);

        vm.Session = Session;
        await vm.CancelCommand.ExecuteAsync(vm.Items.Single(i => i.IsPending));
        Assert.Equal("Nothing is scheduled.", vm.StatusText);
        Assert.Contains(await store.ListAsync(), a => a.Status == ScheduledActionStatus.Cancelled);
    }

    [Fact]
    public async Task Monitor_reports_what_ran()
    {
        var store = Store;
        var user = LicensedUser();
        await store.SaveAsync(Action(user, ScheduledActionKind.DisableAccount, TimeSpan.FromMinutes(-1)));
        var monitor = new ScheduleMonitor(Runner(store));
        IReadOnlyList<ScheduledAction>? ran = null;
        monitor.Ran += (_, actions) => ran = actions;

        await monitor.CheckAsync(Session);

        Assert.Single(ran!);
        File.WriteAllText(store.Path, "not json");
        string? failure = null;
        monitor.Failed += (_, message) => failure = message;
        Assert.Empty(await monitor.CheckAsync(Session));
        Assert.Contains("not valid", failure);
    }

    private sealed class ScriptedDialogs(bool confirm) : Presentation.Dialogs.IOperationDialogs
    {
        public Task<bool> ConfirmAsync(string title, IReadOnlyList<PlannedChange> changes) => Task.FromResult(confirm);

        public Task ShowResultAsync(string title, string message, bool succeeded, string? secret = null) => Task.CompletedTask;
    }
}
