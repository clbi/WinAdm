using WinAdm.Core.Abstractions;
using WinAdm.Core.Reports;
using WinAdm.Demo;
using WinAdm.Presentation.ViewModels.Reports;

namespace WinAdm.Core.Tests.Reports;

/// <summary>The two report windows against the demo tenant, the way a user sees them in demo mode.</summary>
public sealed class ReportViewModelTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "winadm-reports-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, recursive: true);
        }
    }

    [Fact]
    public async Task Demo_security_overview_has_findings_in_every_section()
    {
        var vm = new SecurityOverviewViewModel(new DemoReportSource(new DemoData()), TimeProvider.System);

        await vm.RefreshAsync();

        Assert.NotEmpty(vm.WithoutMfa);
        Assert.NotEmpty(vm.Inactive);
        Assert.NotEmpty(vm.Privileged);
        Assert.Contains(vm.Privileged, p => p.Role == "Global Administrator");
        Assert.NotEmpty(vm.ExpiredPasswords);
        Assert.NotEmpty(vm.RiskySignIns);
        Assert.False(vm.HasWarnings);
        Assert.EndsWith("%", vm.MfaCoverageText);
        Assert.Contains("demo data as of 2026-12-01", vm.StatusText);
    }

    [Fact]
    public async Task Every_demo_company_has_privileged_roles_and_licenses()
    {
        foreach (var company in DemoCompany.All)
        {
            var source = new DemoReportSource(new DemoData(company));
            var security = await source.GetSecurityDataAsync();
            var licenses = await source.GetLicenseDataAsync();

            Assert.Contains(security.RoleAssignments, r => r.RoleName == "Global Administrator");
            Assert.All(licenses.Licenses, l => Assert.True(l.PurchasedUnits >= l.ConsumedUnits));
            Assert.Contains(licenses.Licenses, l => l.ConsumedUnits > 0);
        }
    }

    [Fact]
    public async Task Demo_results_do_not_drift_with_the_real_clock()
    {
        var data = new DemoData();
        var early = new SecurityOverviewViewModel(new DemoReportSource(data), new FixedClock(new DateTimeOffset(2026, 12, 2, 0, 0, 0, TimeSpan.Zero)));
        var late = new SecurityOverviewViewModel(new DemoReportSource(data), new FixedClock(new DateTimeOffset(2028, 1, 1, 0, 0, 0, TimeSpan.Zero)));

        await early.RefreshAsync();
        await late.RefreshAsync();

        Assert.Equal(early.Inactive.Count, late.Inactive.Count);
        Assert.Equal(early.ExpiredPasswords.Count, late.ExpiredPasswords.Count);
    }

    [Fact]
    public async Task Changing_a_threshold_recomputes_without_reading_again()
    {
        var source = new CountingSource(new DemoReportSource(new DemoData()));
        var vm = new SecurityOverviewViewModel(source, TimeProvider.System);
        await vm.RefreshAsync();
        var before = vm.Inactive.Count;

        vm.InactiveAfterDays = 5;

        Assert.True(vm.Inactive.Count > before);
        Assert.Equal(1, source.Reads);
    }

    [Fact]
    public async Task Security_csv_has_one_row_per_finding()
    {
        var vm = new SecurityOverviewViewModel(new DemoReportSource(new DemoData()), TimeProvider.System);
        await vm.RefreshAsync();

        var lines = vm.ExportCsv().TrimEnd().Split(Environment.NewLine);

        Assert.Equal("Finding,Name,UPN,Detail,Notes", lines[0]);
        Assert.Equal(vm.WithoutMfa.Count + vm.Inactive.Count + vm.Privileged.Count + vm.ExpiredPasswords.Count + vm.RiskySignIns.Count, lines.Length - 1);
    }

    [Fact]
    public async Task Demo_license_report_shows_monthly_cost_and_waste()
    {
        var vm = new LicenseOptimizationViewModel(new DemoReportSource(new DemoData()), new JsonLicensePriceStore(Path.Combine(_root, "p.json")), TimeProvider.System);

        await vm.RefreshAsync();

        Assert.Equal(3, vm.Usage.Count);
        Assert.All(vm.Usage, u => Assert.True(u.Unassigned > 0));
        Assert.NotEmpty(vm.Candidates);
        Assert.Contains(vm.Candidates, c => c.Reason == "Disabled account");
        Assert.NotNull(vm.Report);
        Assert.True(vm.Report!.TotalMonthlyWaste > 0);
        Assert.EndsWith("USD", vm.TotalWasteText);
    }

    [Fact]
    public async Task Editing_a_price_updates_totals_and_is_saved()
    {
        var path = Path.Combine(_root, "p.json");
        var vm = new LicenseOptimizationViewModel(new DemoReportSource(new DemoData()), new JsonLicensePriceStore(path), TimeProvider.System);
        await vm.RefreshAsync();
        var e3 = vm.Usage.Single(u => u.SkuPartNumber == "SPE_E3");
        var before = vm.Report!.TotalMonthlyCost;

        e3.PriceText = (100m).ToString(System.Globalization.CultureInfo.CurrentCulture);
        await vm.PendingSave!;

        Assert.Equal(before + ((100m - 39m) * e3.Purchased), vm.Report!.TotalMonthlyCost);
        Assert.Same(e3, vm.Usage.Single(u => u.SkuPartNumber == "SPE_E3"));
        Assert.Equal(100m, (await new JsonLicensePriceStore(path).LoadAsync()).PriceFor("SPE_E3"));

        e3.PriceText = "not a number";
        Assert.Equal(100m, e3.Usage.MonthlyPrice);
    }

    [Fact]
    public async Task Disabling_a_user_in_the_demo_shows_up_as_a_license_to_reclaim()
    {
        var data = new DemoData();
        var vm = new LicenseOptimizationViewModel(new DemoReportSource(data), new JsonLicensePriceStore(Path.Combine(_root, "p.json")), TimeProvider.System);
        await vm.RefreshAsync();
        var user = data.Users.First(u => u.Enabled && !vm.Candidates.Any(c => c.UserPrincipalName == u.UserPrincipalName));

        var writer = new DemoDirectoryWriter(data, TimeProvider.System);
        await writer.SetEnabledAsync(user.Id, false);
        await vm.RefreshAsync();

        Assert.Contains(vm.Candidates, c => c.UserPrincipalName == user.UserPrincipalName && c.Reason == "Disabled account");
    }

    private sealed class FixedClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    private sealed class CountingSource(ISecurityReportSource inner) : ISecurityReportSource
    {
        public int Reads { get; private set; }

        public Task<SecurityData> GetSecurityDataAsync(CancellationToken cancellationToken = default)
        {
            Reads++;
            return inner.GetSecurityDataAsync(cancellationToken);
        }
    }
}
