using WinAdm.Core.Model;

namespace WinAdm.Core.Reports;

/// <summary>A license the tenant has bought (a subscribed SKU) and how many seats are in use.</summary>
public sealed record SubscribedLicense(string SkuId, string SkuPartNumber, string Name, int PurchasedUnits, int ConsumedUnits);

/// <summary>A user that holds at least one license, with what decides whether the license is wasted.</summary>
public sealed record LicensedUser(UserSummary User, DateTimeOffset? LastSignIn, IReadOnlyList<string> SkuIds);

/// <summary>Everything license optimization is computed from.</summary>
/// <param name="SignInsAvailable">False when last sign-in could not be read, so inactive users cannot be found.</param>
public sealed record LicenseData(IReadOnlyList<SubscribedLicense> Licenses, IReadOnlyList<LicensedUser> Users, bool SignInsAvailable = true)
{
    /// <summary>The moment the data describes. Null means now; the demo sets its fixed reference date so ages stay stable.</summary>
    public DateTimeOffset? AsOf { get; init; }
}

/// <summary>Reads subscribed licenses and who holds them. Demo and Graph have one implementation each.</summary>
public interface ILicenseReportSource
{
    Task<LicenseData> GetLicenseDataAsync(CancellationToken cancellationToken = default);
}
