using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using WinAdm.Core.Reports;

namespace WinAdm.Presentation.ViewModels.Reports;

/// <summary>One SKU row. The price is editable; editing it recomputes the totals and saves the price list.</summary>
public sealed partial class LicenseUsageRow(LicenseUsage usage, Action<LicenseUsageRow> priceChanged) : ObservableObject
{
    public LicenseUsage Usage { get; private set; } = usage;

    public string Name => Usage.License.Name;

    public string SkuPartNumber => Usage.License.SkuPartNumber;

    public int Purchased => Usage.License.PurchasedUnits;

    public int Assigned => Usage.License.ConsumedUnits;

    public int Unassigned => Usage.Unassigned;

    public int AssignedToDisabled => Usage.AssignedToDisabled;

    public int AssignedToInactive => Usage.AssignedToInactive;

    public int Wasted => Usage.Wasted;

    public string MonthlyCost => Money(Usage.MonthlyCost);

    public string MonthlyWaste => Money(Usage.MonthlyWaste);

    /// <summary>Monthly price per seat as typed by the admin. Empty means "no price"; the SKU is left out of totals.</summary>
    public string PriceText
    {
        get => Usage.MonthlyPrice?.ToString("0.00", CultureInfo.CurrentCulture) ?? string.Empty;
        set
        {
            decimal? price = string.IsNullOrWhiteSpace(value) ? null
                : decimal.TryParse(value, NumberStyles.Number, CultureInfo.CurrentCulture, out var p) && p >= 0 ? p
                : Usage.MonthlyPrice;
            if (price != Usage.MonthlyPrice)
            {
                Usage = Usage with { MonthlyPrice = price };
                priceChanged(this);
            }

            OnPropertyChanged();
        }
    }

    internal void Update(LicenseUsage usage)
    {
        Usage = usage;
        OnPropertyChanged(string.Empty);
    }

    internal static string Money(decimal? value) => value is { } v ? v.ToString("N2", CultureInfo.CurrentCulture) : "—";
}

public sealed record ReclaimRow(string DisplayName, string UserPrincipalName, string Department, string Reason, string LastSignIn, string Licenses, string MonthlySaving);

/// <summary>
/// The license optimization window: seats nobody uses, licenses held by disabled or inactive accounts, and what
/// they cost each month. Read-only; removing licenses is done from the user card or offboarding.
/// </summary>
public sealed partial class LicenseOptimizationViewModel(ILicenseReportSource source, JsonLicensePriceStore priceStore, TimeProvider clock) : ObservableObject
{
    private LicenseData? _data;
    private LicensePriceList _prices = new();

    public ObservableCollection<LicenseUsageRow> Usage { get; } = [];

    public ObservableCollection<ReclaimRow> Candidates { get; } = [];

    [ObservableProperty]
    public partial int InactiveAfterDays { get; set; } = SecurityPolicy.Default.InactiveAfterDays;

    [ObservableProperty]
    public partial LicenseReport? Report { get; private set; }

    [ObservableProperty]
    public partial bool IsBusy { get; private set; }

    [ObservableProperty]
    public partial string StatusText { get; private set; } = string.Empty;

    public string Currency => _prices.Currency;

    public string TotalCostText => Report is null ? "—" : $"{LicenseUsageRow.Money(Report.TotalMonthlyCost)} {Currency}";

    public string TotalWasteText => Report is null ? "—" : $"{LicenseUsageRow.Money(Report.TotalMonthlyWaste)} {Currency}";

    public string WastedSeatsText => Report?.TotalWastedSeats.ToString(CultureInfo.CurrentCulture) ?? "—";

    public string YearlyWasteText => Report is null ? "—" : $"{LicenseUsageRow.Money(Report.TotalMonthlyWaste * 12)} {Currency}";

    /// <summary>Shown under the totals: which SKUs have no price, and whether inactive users could be checked.</summary>
    public string? Notice { get; private set; }

    [RelayCommand]
    public async Task RefreshAsync(CancellationToken cancellationToken = default)
    {
        IsBusy = true;
        StatusText = "Reading licenses…";
        try
        {
            _prices = await priceStore.LoadAsync(cancellationToken);
            _data = await source.GetLicenseDataAsync(cancellationToken);
            Apply(rebuildRows: true);
        }
        catch (OperationCanceledException)
        {
            StatusText = "Cancelled";
        }
        catch (Exception ex)
        {
            StatusText = $"Could not read licenses: {ex.Message}";
        }
        finally
        {
            IsBusy = false;
        }
    }

    /// <summary>Puts every price back to the built-in list prices.</summary>
    [RelayCommand]
    private async Task ResetPricesAsync()
    {
        _prices = new LicensePriceList(_prices.Currency);
        await priceStore.SaveAsync(_prices);
        Apply(rebuildRows: true);
    }

    partial void OnInactiveAfterDaysChanged(int value) => Apply(rebuildRows: false);

    /// <summary>Saves the task so tests can await the write.</summary>
    internal Task? PendingSave { get; private set; }

    private void OnPriceChanged(LicenseUsageRow row)
    {
        _prices.SetPrice(row.SkuPartNumber, row.Usage.MonthlyPrice);
        PendingSave = priceStore.SaveAsync(_prices);
        Apply(rebuildRows: false);
    }

    private void Apply(bool rebuildRows)
    {
        if (_data is null)
        {
            return;
        }

        var now = _data.AsOf ?? clock.GetUtcNow();
        var report = LicenseOptimizer.Analyze(_data, _prices, Math.Max(1, InactiveAfterDays), now);

        if (rebuildRows || Usage.Count != report.Usage.Count)
        {
            Usage.Clear();
            foreach (var usage in report.Usage)
            {
                Usage.Add(new LicenseUsageRow(usage, OnPriceChanged));
            }
        }
        else
        {
            // Keep the row objects (and the cell being edited) and only refresh their numbers.
            var bySku = report.Usage.ToDictionary(u => u.License.SkuId, StringComparer.OrdinalIgnoreCase);
            foreach (var row in Usage)
            {
                row.Update(bySku[row.Usage.License.SkuId]);
            }
        }

        Candidates.Clear();
        foreach (var c in report.Candidates)
        {
            Candidates.Add(new ReclaimRow(
                c.User.DisplayName,
                c.User.UserPrincipalName,
                c.User.Department ?? string.Empty,
                c.Reason == ReclaimReason.Disabled ? "Disabled account" : $"No sign-in for {(c.DaysSinceSignIn is { } d ? $"{d} days" : "ever")}",
                c.LastSignIn is { } s ? s.ToLocalTime().ToString("yyyy-MM-dd", CultureInfo.CurrentCulture) : "Never",
                string.Join(", ", c.Licenses.Select(l => l.Name)),
                LicenseUsageRow.Money(c.MonthlySaving)));
        }

        var notices = new List<string>();
        if (report.Unpriced.Count > 0)
        {
            notices.Add($"No price set for {string.Join(", ", report.Unpriced.Select(l => l.Name))}; left out of the totals.");
        }

        if (!report.SignInsAvailable)
        {
            notices.Add("Last sign-in could not be read (needs Reports Reader and Entra ID P1), so only disabled accounts are listed.");
        }

        notices.Add("Prices are estimates per user and month. Edit them to match your agreement.");
        Notice = string.Join(" ", notices);

        Report = report;
        StatusText = $"{report.Usage.Count} licenses, {report.Candidates.Count} accounts to review" + (_data.AsOf is { } asOf ? $" · demo data as of {asOf:yyyy-MM-dd}" : string.Empty);
        OnPropertyChanged(nameof(Currency));
        OnPropertyChanged(nameof(TotalCostText));
        OnPropertyChanged(nameof(TotalWasteText));
        OnPropertyChanged(nameof(WastedSeatsText));
        OnPropertyChanged(nameof(YearlyWasteText));
        OnPropertyChanged(nameof(Notice));
    }

    public string ExportCsv() => Csv.Write(
        ["Name", "UPN", "Department", "Reason", "Last sign-in", "Licenses", $"Monthly saving ({Currency})"],
        Report?.Candidates.Select(c => new object?[]
        {
            c.User.DisplayName, c.User.UserPrincipalName, c.User.Department, c.Reason, c.LastSignIn,
            string.Join("; ", c.Licenses.Select(l => l.Name)), c.MonthlySaving,
        }) ?? []);
}
