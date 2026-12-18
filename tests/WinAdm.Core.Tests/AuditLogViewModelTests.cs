using WinAdm.Core.Abstractions;
using WinAdm.Demo;
using WinAdm.Core.Audit;
using WinAdm.Presentation.Dialogs;
using WinAdm.Presentation.ViewModels;

namespace WinAdm.Core.Tests;

public class AuditLogViewModelTests
{
    private static readonly TimeZoneInfo Stockholm = TimeZoneInfo.CreateCustomTimeZone("Test+1", TimeSpan.FromHours(1), "Test+1", "Test+1");

    private sealed class FixedClock(DateTimeOffset now, TimeZoneInfo zone) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;

        public override TimeZoneInfo LocalTimeZone => zone;
    }

    private static readonly FixedClock Clock = new(new DateTimeOffset(2026, 12, 17, 12, 0, 0, TimeSpan.Zero), Stockholm);

    private sealed class FakeSaveDialog(string? answer) : IFileSaveDialog
    {
        public string? SuggestedName { get; private set; }

        public string? Extension { get; private set; }

        public string? AskForSavePath(string title, string suggestedFileName, string fileTypeName, string extension)
        {
            SuggestedName = suggestedFileName;
            Extension = extension;
            return answer;
        }
    }

    private static async Task<(AuditLogViewModel Vm, InMemoryAuditLog Log)> CreateAsync(IFileSaveDialog? saveDialog = null)
    {
        var log = new InMemoryAuditLog();
        // 2026-12-15 23:30 UTC is 2026-12-16 00:30 local.
        await log.AppendAsync(new AuditEntry(new DateTimeOffset(2026, 12, 15, 23, 30, 0, TimeSpan.Zero), "admin@fab.example", "Fabrikam", "Disable account", true,
            [new PlannedChange("anna@fab.example", "accountEnabled", "true", "false")], null));
        await log.AppendAsync(new AuditEntry(new DateTimeOffset(2026, 12, 16, 10, 0, 0, TimeSpan.Zero), "helpdesk@fab.example", "Fabrikam", "Reset password", false,
            [], "Access denied"));
        await log.AppendAsync(new AuditEntry(new DateTimeOffset(2026, 12, 17, 8, 0, 0, TimeSpan.Zero), "admin@fab.example", "Fabrikam", "Add to group", true,
            [new PlannedChange("carl@fab.example", "memberOf", null, "Finance"), new PlannedChange("dana@fab.example", "memberOf", null, "Finance")], null));
        var vm = new AuditLogViewModel(log, Clock, saveDialog);
        await vm.RefreshAsync();
        return (vm, log);
    }

    [Fact]
    public async Task Shows_all_entries_newest_first_in_local_time()
    {
        var (vm, _) = await CreateAsync();

        Assert.Equal(["Add to group", "Reset password", "Disable account"], vm.Entries.Select(e => e.Operation));
        Assert.Equal("2026-12-16 00:30:00", vm.Entries[2].TimeText);
        Assert.Equal("3 entries", vm.StatusText);
        Assert.Same(vm.Entries[0], vm.SelectedEntry);
    }

    [Fact]
    public async Task Entry_rows_summarise_changes()
    {
        var (vm, _) = await CreateAsync();

        Assert.Equal("carl@fab.example, dana@fab.example (2 changes)", vm.Entries[0].Summary);
        Assert.Equal("Access denied", vm.Entries[1].Summary);
        Assert.Equal("Failed", vm.Entries[1].OutcomeText);
        Assert.Equal("anna@fab.example: accountEnabled", vm.Entries[2].Summary);
        var change = vm.Entries[0].Changes[0];
        Assert.Equal("—", change.Before);
        Assert.Equal("Finance", change.After);
    }

    [Fact]
    public async Task Typing_in_search_filters()
    {
        var (vm, _) = await CreateAsync();

        vm.SearchText = "ANNA";
        await vm.PendingLoad!;

        Assert.Equal(["Disable account"], vm.Entries.Select(e => e.Operation));
        Assert.Equal("1 entry", vm.StatusText);
    }

    [Fact]
    public async Task Outcome_filter()
    {
        var (vm, _) = await CreateAsync();

        vm.Outcome = AuditOutcome.Failed;
        await vm.PendingLoad!;

        Assert.Equal(["Reset password"], vm.Entries.Select(e => e.Operation));
    }

    [Fact]
    public async Task Date_filters_use_whole_local_days()
    {
        var (vm, _) = await CreateAsync();

        vm.FromDate = new DateTime(2026, 12, 16);
        vm.ToDate = new DateTime(2026, 12, 16);
        await vm.PendingLoad!;

        // The 00:30 local entry belongs to the 16th even though it is the 15th in UTC; the 17th is excluded.
        Assert.Equal(["Reset password", "Disable account"], vm.Entries.Select(e => e.Operation));
        var query = vm.BuildQuery();
        Assert.Equal(new DateTimeOffset(2026, 12, 15, 23, 0, 0, TimeSpan.Zero), query.Since);
        Assert.Equal(new DateTimeOffset(2026, 12, 16, 23, 0, 0, TimeSpan.Zero), query.Until);
    }

    [Fact]
    public async Task No_match_and_clear_filters()
    {
        var (vm, _) = await CreateAsync();

        vm.SearchText = "nobody";
        await vm.PendingLoad!;
        Assert.Empty(vm.Entries);
        Assert.Null(vm.SelectedEntry);
        Assert.Equal("No entries match the filter.", vm.StatusText);

        vm.ClearFiltersCommand.Execute(null);
        await vm.PendingLoad!;
        Assert.Equal(3, vm.Entries.Count);
        Assert.Equal(string.Empty, vm.SearchText);
    }

    [Fact]
    public async Task Empty_log_says_so()
    {
        var vm = new AuditLogViewModel(new InMemoryAuditLog(), Clock);

        await vm.RefreshAsync();

        Assert.Equal("No changes have been logged yet.", vm.StatusText);
    }

    [Fact]
    public async Task Refresh_picks_up_new_entries()
    {
        var (vm, log) = await CreateAsync();
        await log.AppendAsync(new AuditEntry(Clock.GetUtcNow(), "admin@fab.example", "Fabrikam", "Offboard user", true, [], null));

        await vm.RefreshCommand.ExecuteAsync(null);

        Assert.Equal("Offboard user", vm.Entries[0].Operation);
    }

    [Fact]
    public async Task Refresh_keeps_the_selected_entry()
    {
        var (vm, log) = await CreateAsync();
        vm.SelectedEntry = vm.Entries[1];
        await log.AppendAsync(new AuditEntry(Clock.GetUtcNow(), "admin@fab.example", "Fabrikam", "Offboard user", true, [], null));

        await vm.RefreshAsync();

        Assert.Equal("Reset password", vm.SelectedEntry!.Operation);
    }

    [Fact]
    public async Task Verify_is_only_offered_for_verifiable_logs()
    {
        var (vm, _) = await CreateAsync();

        Assert.False(vm.CanVerify);
        Assert.False(vm.VerifyCommand.CanExecute(null));
    }

    [Fact]
    public async Task Verify_reports_an_intact_sqlite_log()
    {
        using var db = new TempDatabase();
        await db.Log.AppendAsync(new AuditEntry(Clock.GetUtcNow(), "admin@fab.example", "Fabrikam", "Disable account", true, [], null));
        var vm = new AuditLogViewModel(db.Log, Clock);

        await vm.VerifyCommand.ExecuteAsync(null);

        Assert.True(vm.IsIntact);
        Assert.Equal("Log intact: all 1 entries match their checksums.", vm.IntegrityText);
    }

    [Fact]
    public async Task Admin_and_operation_pickers_list_what_is_in_the_log()
    {
        var (vm, log) = await CreateAsync();

        Assert.Equal([AuditLogViewModel.AllAdmins, "admin@fab.example", "helpdesk@fab.example"], vm.Actors);
        Assert.Equal([AuditLogViewModel.AllOperations, "Add to group", "Disable account", "Reset password"], vm.Operations);

        await log.AppendAsync(new AuditEntry(Clock.GetUtcNow(), "boss@fab.example", "Fabrikam", "Offboard user", true, [], null));
        await vm.RefreshAsync();
        Assert.Equal("boss@fab.example", vm.Actors[2]);
        Assert.Equal("Offboard user", vm.Operations[3]);
    }

    [Fact]
    public async Task Admin_and_operation_filters()
    {
        var (vm, _) = await CreateAsync();

        vm.ActorFilter = "admin@fab.example";
        await vm.PendingLoad!;
        Assert.Equal(["Add to group", "Disable account"], vm.Entries.Select(e => e.Operation));

        vm.OperationFilter = "Disable account";
        await vm.PendingLoad!;
        Assert.Equal(["Disable account"], vm.Entries.Select(e => e.Operation));

        vm.ClearFiltersCommand.Execute(null);
        await vm.PendingLoad!;
        Assert.Equal(AuditLogViewModel.AllAdmins, vm.ActorFilter);
        Assert.Equal(AuditLogViewModel.AllOperations, vm.OperationFilter);
        Assert.Equal(3, vm.Entries.Count);
    }

    [Fact]
    public async Task Export_writes_every_matching_entry_in_the_chosen_format()
    {
        var path = Path.Combine(Path.GetTempPath(), $"winadm-export-{Guid.NewGuid():n}.cef");
        var dialog = new FakeSaveDialog(path);
        var (vm, _) = await CreateAsync(dialog);
        try
        {
            vm.SearchText = "fab.example";
            await vm.PendingLoad!;
            vm.ExportFormat = vm.ExportFormats.Single(f => f.Format == AuditExportFormat.Cef);

            await vm.ExportCommand.ExecuteAsync(null);

            Assert.Equal(".cef", dialog.Extension);
            Assert.Equal("winadm-change-log-20261217-1300.cef", dialog.SuggestedName);
            var lines = await File.ReadAllLinesAsync(path);
            Assert.Equal(4, lines.Length); // Two changes, one entry without changes, one with one change.
            Assert.All(lines, l => Assert.StartsWith("CEF:0|WinAdm|WinAdm|", l));
            Assert.Equal($"Exported 3 entries to {path}", vm.ExportText);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public async Task Export_ignores_the_page_limit()
    {
        var path = Path.Combine(Path.GetTempPath(), $"winadm-export-{Guid.NewGuid():n}.json");
        var log = new InMemoryAuditLog();
        for (var i = 0; i < AuditLogViewModel.PageSize + 10; i++)
        {
            await log.AppendAsync(new AuditEntry(Clock.GetUtcNow().AddMinutes(-i), "admin@fab.example", "Fabrikam", "Disable account", true, [], null));
        }

        var vm = new AuditLogViewModel(log, Clock, new FakeSaveDialog(path)) { ExportFormat = null };
        vm.ExportFormat = vm.ExportFormats.Single(f => f.Format == AuditExportFormat.Json);
        await vm.RefreshAsync();
        try
        {
            await vm.ExportCommand.ExecuteAsync(null);

            Assert.Equal(AuditLogViewModel.PageSize, vm.Entries.Count);
            using var doc = System.Text.Json.JsonDocument.Parse(await File.ReadAllTextAsync(path));
            Assert.Equal(AuditLogViewModel.PageSize + 10, doc.RootElement.GetArrayLength());
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public async Task Cancelling_the_save_dialog_writes_nothing()
    {
        var (vm, _) = await CreateAsync(new FakeSaveDialog(null));

        await vm.ExportCommand.ExecuteAsync(null);

        Assert.Null(vm.ExportText);
    }

    [Fact]
    public async Task Export_is_not_offered_without_a_save_dialog()
    {
        var (vm, _) = await CreateAsync();

        Assert.False(vm.CanExport);
        Assert.False(vm.ExportCommand.CanExecute(null));
    }

    [Fact]
    public async Task Export_reports_a_write_error()
    {
        var path = Path.Combine(Path.GetTempPath(), $"winadm-missing-{Guid.NewGuid():n}", "out.csv");
        var (vm, _) = await CreateAsync(new FakeSaveDialog(path));

        await vm.ExportCommand.ExecuteAsync(null);

        Assert.StartsWith("Could not export the change log:", vm.ExportText);
    }
}
