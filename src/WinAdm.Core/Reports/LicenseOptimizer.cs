using WinAdm.Core.Model;

namespace WinAdm.Core.Reports;

public enum ReclaimReason
{
    /// <summary>The account is disabled but still holds the license.</summary>
    Disabled,

    /// <summary>The account has not signed in for longer than the threshold.</summary>
    Inactive,
}

/// <summary>One SKU: how many seats are paid for, used and wasted, and what that costs each month.</summary>
public sealed record LicenseUsage(
    SubscribedLicense License,
    decimal? MonthlyPrice,
    int Unassigned,
    int AssignedToDisabled,
    int AssignedToInactive)
{
    public int Wasted => Unassigned + AssignedToDisabled + AssignedToInactive;

    public decimal? MonthlyCost => MonthlyPrice * License.PurchasedUnits;

    public decimal? MonthlyWaste => MonthlyPrice * Wasted;
}

/// <summary>A user whose licenses could be removed, and what that would save.</summary>
public sealed record ReclaimCandidate(UserSummary User, ReclaimReason Reason, DateTimeOffset? LastSignIn, int? DaysSinceSignIn, IReadOnlyList<SubscribedLicense> Licenses, decimal? MonthlySaving);

public sealed record LicenseReport(IReadOnlyList<LicenseUsage> Usage, IReadOnlyList<ReclaimCandidate> Candidates, string Currency, bool SignInsAvailable)
{
    public decimal TotalMonthlyCost => Usage.Sum(u => u.MonthlyCost ?? 0);

    public decimal TotalMonthlyWaste => Usage.Sum(u => u.MonthlyWaste ?? 0);

    public int TotalWastedSeats => Usage.Sum(u => u.Wasted);

    /// <summary>SKUs with seats but no price, so the totals leave them out.</summary>
    public IReadOnlyList<SubscribedLicense> Unpriced => Usage.Where(u => u.MonthlyPrice is null && u.License.PurchasedUnits > 0).Select(u => u.License).ToList();
}

/// <summary>Finds unused and wasted licenses and prices them. Pure, so it is tested without any directory.</summary>
public static class LicenseOptimizer
{
    public static LicenseReport Analyze(LicenseData data, LicensePriceList prices, int inactiveAfterDays, DateTimeOffset now)
    {
        var bySku = data.Licenses.ToDictionary(l => l.SkuId, StringComparer.OrdinalIgnoreCase);

        var candidates = new List<ReclaimCandidate>();
        foreach (var user in data.Users)
        {
            var reason = !user.User.Enabled ? ReclaimReason.Disabled
                : data.SignInsAvailable && (user.LastSignIn is not { } last || (now - last).TotalDays > inactiveAfterDays) ? ReclaimReason.Inactive
                : (ReclaimReason?)null;
            if (reason is null)
            {
                continue;
            }

            var licenses = user.SkuIds.Select(id => bySku.GetValueOrDefault(id)).OfType<SubscribedLicense>().ToList();
            if (licenses.Count == 0)
            {
                continue;
            }

            var skuPrices = licenses.Select(l => prices.PriceFor(l.SkuPartNumber)).ToList();
            decimal? saving = skuPrices.All(p => p is null) ? null : skuPrices.Sum(p => p ?? 0);
            candidates.Add(new ReclaimCandidate(
                user.User, reason.Value, user.LastSignIn, user.LastSignIn is { } s ? (int)(now - s).TotalDays : null, licenses, saving));
        }

        var usage = data.Licenses
            .Select(l => new LicenseUsage(
                l,
                prices.PriceFor(l.SkuPartNumber),
                Unassigned: Math.Max(0, l.PurchasedUnits - l.ConsumedUnits),
                AssignedToDisabled: candidates.Count(c => c.Reason == ReclaimReason.Disabled && c.Licenses.Contains(l)),
                AssignedToInactive: candidates.Count(c => c.Reason == ReclaimReason.Inactive && c.Licenses.Contains(l))))
            .OrderByDescending(u => u.MonthlyWaste ?? 0)
            .ThenBy(u => u.License.Name, StringComparer.CurrentCultureIgnoreCase)
            .ToList();

        var ordered = candidates
            .OrderByDescending(c => c.MonthlySaving ?? 0)
            .ThenBy(c => c.User.DisplayName, StringComparer.CurrentCultureIgnoreCase)
            .ToList();

        return new LicenseReport(usage, ordered, prices.Currency, data.SignInsAvailable);
    }
}
