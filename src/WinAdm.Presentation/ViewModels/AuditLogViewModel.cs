using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using WinAdm.Core.Abstractions;
using WinAdm.Core.Audit;
using WinAdm.Presentation.Dialogs;

namespace WinAdm.Presentation.ViewModels;

/// <summary>The change log window: every change WinAdm made, newest first, with filters and export. Read-only by design.</summary>
public sealed partial class AuditLogViewModel(IAuditLog log, TimeProvider clock, IFileSaveDialog? saveDialog = null) : ObservableObject
{
    /// <summary>Most entries shown at once. A narrower filter shows older entries. Exports are not limited.</summary>
    public const int PageSize = 500;

    /// <summary>The first item of <see cref="Actors"/>: no filter on admin.</summary>
    public const string AllAdmins = "All admins";

    /// <summary>The first item of <see cref="Operations"/>: no filter on operation.</summary>
    public const string AllOperations = "All operations";

    private CancellationTokenSource? _loadCts;

    public ObservableCollection<AuditEntryViewModel> Entries { get; } = [];

    public IReadOnlyList<AuditOutcome> Outcomes { get; } = [AuditOutcome.Any, AuditOutcome.Succeeded, AuditOutcome.Failed];

    public bool CanVerify => log is IVerifiableAuditLog;

    /// <summary>Admins seen in the log, after <see cref="AllAdmins"/>. Items are only ever added, so a selection stays valid.</summary>
    public ObservableCollection<string> Actors { get; } = [AllAdmins];

    /// <summary>Operations seen in the log, after <see cref="AllOperations"/>.</summary>
    public ObservableCollection<string> Operations { get; } = [AllOperations];

    private static readonly IReadOnlyList<ExportFormatOption> AllExportFormats =
        Enum.GetValues<AuditExportFormat>().Select(f => new ExportFormatOption(f, AuditExporter.DisplayName(f))).ToList();

    public IReadOnlyList<ExportFormatOption> ExportFormats => AllExportFormats;

    public bool CanExport => saveDialog is not null;

    [ObservableProperty]
    public partial string ActorFilter { get; set; } = AllAdmins;

    [ObservableProperty]
    public partial string OperationFilter { get; set; } = AllOperations;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ExportCommand))]
    public partial ExportFormatOption? ExportFormat { get; set; } = AllExportFormats[0];

    /// <summary>The outcome of the last export.</summary>
    [ObservableProperty]
    public partial string? ExportText { get; private set; }

    [ObservableProperty]
    public partial string SearchText { get; set; } = string.Empty;

    /// <summary>First day to show, in local time. Null shows everything before <see cref="ToDate"/>.</summary>
    [ObservableProperty]
    public partial DateTime? FromDate { get; set; }

    /// <summary>Last day to show, inclusive, in local time.</summary>
    [ObservableProperty]
    public partial DateTime? ToDate { get; set; }

    [ObservableProperty]
    public partial AuditOutcome Outcome { get; set; } = AuditOutcome.Any;

    [ObservableProperty]
    public partial AuditEntryViewModel? SelectedEntry { get; set; }

    [ObservableProperty]
    public partial string StatusText { get; private set; } = string.Empty;

    [ObservableProperty]
    public partial string? IntegrityText { get; private set; }

    [ObservableProperty]
    public partial bool? IsIntact { get; private set; }

    [ObservableProperty]
    public partial bool IsBusy { get; private set; }

    /// <summary>The query the current filters describe.</summary>
    public AuditQuery BuildQuery()
    {
        var zone = clock.LocalTimeZone;
        DateTimeOffset? since = FromDate is { } from ? StartOfLocalDay(from.Date, zone) : null;
        DateTimeOffset? until = ToDate is { } to ? StartOfLocalDay(to.Date.AddDays(1), zone) : null;
        return new AuditQuery(since, until, string.IsNullOrWhiteSpace(SearchText) ? null : SearchText.Trim(), Outcome, PageSize,
            Actor: IsAll(ActorFilter, AllAdmins) ? null : ActorFilter,
            Operation: IsAll(OperationFilter, AllOperations) ? null : OperationFilter);
    }

    private static bool IsAll(string? value, string all) => string.IsNullOrEmpty(value) || value == all;

    /// <summary>Asks where to save, then writes every entry that matches the filters, with no page limit.</summary>
    [RelayCommand(CanExecute = nameof(CanRunExport))]
    private async Task ExportAsync(CancellationToken cancellationToken)
    {
        if (saveDialog is null || ExportFormat is not { } option)
        {
            return;
        }

        var format = option.Format;
        var extension = AuditExporter.FileExtension(format);
        var suggested = $"winadm-change-log-{TimeZoneInfo.ConvertTime(clock.GetUtcNow(), clock.LocalTimeZone):yyyyMMdd-HHmm}{extension}";
        var path = saveDialog.AskForSavePath("Export change log", suggested, option.Name, extension);
        if (string.IsNullOrWhiteSpace(path))
        {
            return;
        }

        ExportText = "Exporting…";
        try
        {
            var entries = await log.QueryAsync(BuildQuery() with { Max = AuditQuery.Unlimited }, cancellationToken);
            var version = typeof(AuditLogViewModel).Assembly.GetName().Version?.ToString(3) ?? "1.0.0";
            await using (var stream = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None, 4096, useAsync: true))
            {
                await AuditExporter.WriteAsync(stream, entries, format, version, cancellationToken);
            }

            ExportText = entries.Count == 1
                ? $"Exported 1 entry to {path}"
                : $"Exported {entries.Count} entries to {path}";
        }
        catch (OperationCanceledException)
        {
            ExportText = "Export cancelled.";
        }
        catch (Exception ex)
        {
            ExportText = $"Could not export the change log: {ex.Message}";
        }
    }

    private bool CanRunExport() => saveDialog is not null && ExportFormat is not null;

    [RelayCommand]
    public Task RefreshAsync()
    {
        _loadCts?.Cancel();
        _loadCts = new CancellationTokenSource();
        return LoadAsync(BuildQuery(), _loadCts.Token);
    }

    [RelayCommand]
    private void ClearFilters()
    {
        _suspendRefresh = true;
        SearchText = string.Empty;
        FromDate = null;
        ToDate = null;
        Outcome = AuditOutcome.Any;
        ActorFilter = AllAdmins;
        OperationFilter = AllOperations;
        _suspendRefresh = false;
        _ = RefreshAsync();
    }

    [RelayCommand(CanExecute = nameof(CanVerify))]
    private async Task VerifyAsync(CancellationToken cancellationToken)
    {
        if (log is not IVerifiableAuditLog verifiable)
        {
            return;
        }

        IntegrityText = "Checking…";
        IsIntact = null;
        try
        {
            var result = await verifiable.VerifyAsync(cancellationToken);
            IsIntact = result.IsIntact;
            IntegrityText = result.IsIntact
                ? $"Log intact: all {result.EntriesChecked} entries match their checksums."
                : $"Log was tampered with: {result.Problem}";
        }
        catch (OperationCanceledException)
        {
            IntegrityText = null;
        }
        catch (Exception ex)
        {
            IntegrityText = $"Could not check the log: {ex.Message}";
        }
    }

    private bool _suspendRefresh;

    partial void OnSearchTextChanged(string value) => AutoRefresh();

    partial void OnFromDateChanged(DateTime? value) => AutoRefresh();

    partial void OnToDateChanged(DateTime? value) => AutoRefresh();

    partial void OnOutcomeChanged(AuditOutcome value) => AutoRefresh();

    partial void OnActorFilterChanged(string value) => AutoRefresh();

    partial void OnOperationFilterChanged(string value) => AutoRefresh();

    /// <summary>The load started by the last filter change. Exposed so tests can await it.</summary>
    internal Task? PendingLoad { get; private set; }

    private void AutoRefresh()
    {
        if (!_suspendRefresh)
        {
            PendingLoad = RefreshAsync();
        }
    }

    private async Task LoadAsync(AuditQuery query, CancellationToken cancellationToken)
    {
        IsBusy = true;
        try
        {
            var entries = await log.QueryAsync(query, cancellationToken);
            if (cancellationToken.IsCancellationRequested)
            {
                return;
            }

            var previous = SelectedEntry?.Entry;
            Entries.Clear();
            foreach (var entry in entries)
            {
                Entries.Add(new AuditEntryViewModel(entry, clock.LocalTimeZone));
            }

            // Keep the admin's place when the list reloads, for example when the window is activated again.
            SelectedEntry = Entries.FirstOrDefault(e => previous is not null && IsSameEntry(e.Entry, previous)) ?? Entries.FirstOrDefault();
            StatusText = entries.Count switch
            {
                0 => IsFiltered ? "No entries match the filter." : "No changes have been logged yet.",
                1 => "1 entry",
                >= PageSize => $"Showing the latest {PageSize} entries. Narrow the filter to see older ones, or export to get all of them.",
                var n => $"{n} entries",
            };

            await LoadFacetsAsync(cancellationToken);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            StatusText = $"Could not read the change log: {ex.Message}";
        }
        finally
        {
            if (!cancellationToken.IsCancellationRequested)
            {
                IsBusy = false;
            }
        }
    }

    private async Task LoadFacetsAsync(CancellationToken cancellationToken)
    {
        var facets = await log.GetFacetsAsync(cancellationToken);
        if (cancellationToken.IsCancellationRequested)
        {
            return;
        }

        AddSorted(Actors, facets.Actors);
        AddSorted(Operations, facets.Operations);
    }

    /// <summary>Adds new values in sorted order after the "All" item. Never removes, so the bound selection is not reset.</summary>
    private static void AddSorted(ObservableCollection<string> target, IEnumerable<string> values)
    {
        foreach (var value in values)
        {
            if (target.Skip(1).Contains(value, StringComparer.OrdinalIgnoreCase))
            {
                continue;
            }

            var index = 1;
            while (index < target.Count && StringComparer.OrdinalIgnoreCase.Compare(target[index], value) < 0)
            {
                index++;
            }

            target.Insert(index, value);
        }
    }

    private static bool IsSameEntry(AuditEntry a, AuditEntry b) =>
        a.Timestamp.UtcTicks == b.Timestamp.UtcTicks && a.Actor == b.Actor && a.Operation == b.Operation && a.Changes.Count == b.Changes.Count;

    private bool IsFiltered => !string.IsNullOrWhiteSpace(SearchText) || FromDate is not null || ToDate is not null || Outcome != AuditOutcome.Any
        || !IsAll(ActorFilter, AllAdmins) || !IsAll(OperationFilter, AllOperations);

    private static DateTimeOffset StartOfLocalDay(DateTime date, TimeZoneInfo zone)
    {
        var local = DateTime.SpecifyKind(date, DateTimeKind.Unspecified);

        // A day can start inside a DST gap; move forward to the first valid time.
        while (zone.IsInvalidTime(local))
        {
            local = local.AddMinutes(30);
        }

        return new DateTimeOffset(local, zone.GetUtcOffset(local));
    }
}

public sealed record ExportFormatOption(AuditExportFormat Format, string Name)
{
    public override string ToString() => Name;
}

public sealed class AuditEntryViewModel
{
    public AuditEntryViewModel(AuditEntry entry, TimeZoneInfo zone)
    {
        Entry = entry;
        TimeText = TimeZoneInfo.ConvertTime(entry.Timestamp, zone).ToString("yyyy-MM-dd HH:mm:ss", System.Globalization.CultureInfo.InvariantCulture);
        Changes = entry.Changes.Select(c => new AuditChangeViewModel(c)).ToList();
        Summary = entry.Changes.Count switch
        {
            0 => entry.Succeeded ? "No changes" : entry.Error ?? "Failed",
            _ => string.Join(", ", entry.Changes.Select(c => c.Target).Distinct(StringComparer.OrdinalIgnoreCase).Take(2))
                 + (entry.Changes.Count > 1 ? $" ({entry.Changes.Count} changes)" : $": {entry.Changes[0].What}"),
        };
    }

    public AuditEntry Entry { get; }

    public string TimeText { get; }

    public string Actor => Entry.Actor;

    public string Tenant => Entry.Tenant;

    public string Operation => Entry.Operation;

    public bool Succeeded => Entry.Succeeded;

    public string OutcomeText => Entry.Succeeded ? "Succeeded" : "Failed";

    public string? Error => Entry.Error;

    public string Summary { get; }

    public IReadOnlyList<AuditChangeViewModel> Changes { get; }
}

public sealed class AuditChangeViewModel(PlannedChange change)
{
    public string Target => change.Target;

    public string What => change.What;

    public string Before => change.Before ?? "—";

    public string After => change.After ?? "—";
}
