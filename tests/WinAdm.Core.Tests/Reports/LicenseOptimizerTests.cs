using WinAdm.Core.Model;
using WinAdm.Core.Reports;

namespace WinAdm.Core.Tests.Reports;

public class LicenseOptimizerTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 18, 12, 0, 0, TimeSpan.Zero);

    private static readonly SubscribedLicense E3 = new("e3", "SPE_E3", "Microsoft 365 E3", 10, 6);
    private static readonly SubscribedLicense Trial = new("trial", "FLOW_FREE", "Power Automate Free", 10000, 2);

    private static LicensedUser Holder(string id, bool enabled = true, int? daysSinceSignIn = 1, params string[] skus) =>
        new(new UserSummary(id, $"User {id}", DirectorySource.EntraId, $"{id}@contoso.com", null, null, null, null, enabled),
            daysSinceSignIn is { } d ? Now.AddDays(-d) : null, skus.Length == 0 ? ["e3"] : skus);

    private static LicenseData Data(params LicensedUser[] users) => new([E3], users);

    [Fact]
    public void Counts_unassigned_disabled_and_inactive_seats_and_prices_them()
    {
        var data = Data(
            Holder("active"), Holder("active2"), Holder("active3"), Holder("active4"),
            Holder("disabled", enabled: false, daysSinceSignIn: 300),
            Holder("inactive", daysSinceSignIn: 120));

        var report = LicenseOptimizer.Analyze(data, new LicensePriceList("USD", new Dictionary<string, decimal> { ["SPE_E3"] = 39m }), 90, Now);

        var usage = Assert.Single(report.Usage);
        Assert.Equal(4, usage.Unassigned);
        Assert.Equal(1, usage.AssignedToDisabled);
        Assert.Equal(1, usage.AssignedToInactive);
        Assert.Equal(6, usage.Wasted);
        Assert.Equal(390m, usage.MonthlyCost);
        Assert.Equal(234m, usage.MonthlyWaste);
        Assert.Equal(234m, report.TotalMonthlyWaste);
        Assert.Equal(["disabled", "inactive"], report.Candidates.Select(c => c.User.Id).Order());
        Assert.All(report.Candidates, c => Assert.Equal(39m, c.MonthlySaving));
    }

    [Fact]
    public void Disabled_wins_over_inactive_and_users_never_signed_in_are_inactive()
    {
        var report = LicenseOptimizer.Analyze(
            Data(Holder("both", enabled: false, daysSinceSignIn: null), Holder("never", daysSinceSignIn: null)), new LicensePriceList(), 90, Now);

        Assert.Equal(ReclaimReason.Disabled, report.Candidates.Single(c => c.User.Id == "both").Reason);
        Assert.Equal(ReclaimReason.Inactive, report.Candidates.Single(c => c.User.Id == "never").Reason);
    }

    [Fact]
    public void Without_sign_in_data_only_disabled_accounts_are_candidates()
    {
        var data = Data(Holder("disabled", enabled: false), Holder("never", daysSinceSignIn: null)) with { SignInsAvailable = false };

        var report = LicenseOptimizer.Analyze(data, new LicensePriceList(), 90, Now);

        Assert.Equal(["disabled"], report.Candidates.Select(c => c.User.Id));
        Assert.False(report.SignInsAvailable);
    }

    [Fact]
    public void Skus_without_a_price_are_left_out_of_totals_and_listed()
    {
        var data = new LicenseData([E3, Trial], [Holder("disabled", enabled: false, skus: ["e3", "trial"])]);

        var report = LicenseOptimizer.Analyze(data, new LicensePriceList("SEK", new Dictionary<string, decimal> { ["SPE_E3"] = 400m }), 90, Now);

        Assert.Equal(["Power Automate Free"], report.Unpriced.Select(l => l.Name));
        Assert.Equal(400m * 5, report.TotalMonthlyWaste); // 4 unassigned + 1 disabled E3.
        Assert.Equal(400m, report.Candidates.Single().MonthlySaving);
        Assert.Equal("SEK", report.Currency);
    }

    [Fact]
    public async Task Price_store_round_trips_edits_and_survives_a_broken_file()
    {
        var path = Path.Combine(Path.GetTempPath(), "winadm-prices-" + Guid.NewGuid().ToString("N"), "demo.json");
        var store = new JsonLicensePriceStore(path);
        try
        {
            var prices = await store.LoadAsync();
            Assert.Equal(39m, prices.PriceFor("SPE_E3"));

            prices.Currency = "SEK";
            prices.SetPrice("SPE_E3", 410m);
            prices.SetPrice("SPE_F1", null);
            await store.SaveAsync(prices);

            var loaded = await store.LoadAsync();
            Assert.Equal("SEK", loaded.Currency);
            Assert.Equal(410m, loaded.PriceFor("spe_e3"));
            Assert.Null(loaded.PriceFor("SPE_F1"));

            await File.WriteAllTextAsync(path, "{ not json");
            Assert.Equal(39m, (await store.LoadAsync()).PriceFor("SPE_E3"));
        }
        finally
        {
            Directory.Delete(Path.GetDirectoryName(path)!, recursive: true);
        }
    }
}
