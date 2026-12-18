using System.Text.Json;

namespace WinAdm.Core.Reports;

/// <summary>
/// Monthly price per license, keyed by SKU part number (for example <c>SPE_E3</c>). Prices differ by agreement
/// and country, so the defaults are only a starting point and the admin edits them in the license window.
/// </summary>
public sealed class LicensePriceList
{
    /// <summary>
    /// Microsoft's US list prices per user and month with annual commitment, after the July 2026 price change.
    /// Estimates: check them against your own agreement.
    /// </summary>
    public static IReadOnlyDictionary<string, decimal> DefaultPrices { get; } = new Dictionary<string, decimal>(StringComparer.OrdinalIgnoreCase)
    {
        ["SPE_E3"] = 39.00m,
        ["SPE_E5"] = 60.00m,
        ["SPE_F1"] = 10.00m, // Microsoft 365 F3
        ["EMSPREMIUM"] = 16.40m, // Enterprise Mobility + Security E5
        ["EMS"] = 10.60m, // Enterprise Mobility + Security E3
        ["O365_BUSINESS_ESSENTIALS"] = 7.00m, // Microsoft 365 Business Basic
        ["O365_BUSINESS_PREMIUM"] = 14.00m, // Microsoft 365 Business Standard
        ["SPB"] = 22.00m, // Microsoft 365 Business Premium
        ["AAD_PREMIUM"] = 6.00m, // Entra ID P1
        ["AAD_PREMIUM_P2"] = 9.00m, // Entra ID P2
    };

    private readonly Dictionary<string, decimal> _prices;

    public LicensePriceList(string currency = "USD", IReadOnlyDictionary<string, decimal>? prices = null)
    {
        Currency = currency;
        _prices = new Dictionary<string, decimal>(prices ?? DefaultPrices, StringComparer.OrdinalIgnoreCase);
    }

    public string Currency { get; set; }

    public IReadOnlyDictionary<string, decimal> Prices => _prices;

    /// <summary>The monthly price, or null when nobody has entered one (free and trial SKUs, unknown SKUs).</summary>
    public decimal? PriceFor(string skuPartNumber) => _prices.TryGetValue(skuPartNumber, out var price) ? price : null;

    public void SetPrice(string skuPartNumber, decimal? price)
    {
        if (price is { } p)
        {
            ArgumentOutOfRangeException.ThrowIfNegative(p);
            _prices[skuPartNumber] = p;
        }
        else
        {
            _prices.Remove(skuPartNumber);
        }
    }
}

/// <summary>Keeps the edited price list in one JSON file, so prices survive restarts. One file per tenant.</summary>
public sealed class JsonLicensePriceStore(string path)
{
    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web) { WriteIndented = true };

    public string Path { get; } = path;

    public async Task<LicensePriceList> LoadAsync(CancellationToken cancellationToken = default)
    {
        if (!File.Exists(Path))
        {
            return new LicensePriceList();
        }

        await using var stream = File.OpenRead(Path);
        try
        {
            var file = await JsonSerializer.DeserializeAsync<PriceFile>(stream, Options, cancellationToken).ConfigureAwait(false);
            return file is null ? new LicensePriceList() : new LicensePriceList(file.Currency ?? "USD", file.Prices ?? []);
        }
        catch (JsonException)
        {
            // A broken file should not hide the report; fall back to the defaults and overwrite on next save.
            return new LicensePriceList();
        }
    }

    public async Task SaveAsync(LicensePriceList prices, CancellationToken cancellationToken = default)
    {
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(Path)!);
        var temp = Path + ".tmp";
        await using (var stream = File.Create(temp))
        {
            var file = new PriceFile(prices.Currency, new Dictionary<string, decimal>(prices.Prices, StringComparer.OrdinalIgnoreCase));
            await JsonSerializer.SerializeAsync(stream, file, Options, cancellationToken).ConfigureAwait(false);
        }

        File.Move(temp, Path, overwrite: true);
    }

    private sealed record PriceFile(string? Currency, Dictionary<string, decimal>? Prices);
}
