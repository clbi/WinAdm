using WinAdm.Core.Abstractions;
using WinAdm.Core.Devices;
using WinAdm.Core.Model;

namespace WinAdm.Demo;

/// <summary>
/// Intune devices, BitLocker keys and LAPS passwords for the demo tenant. Device details are derived
/// from <see cref="DemoData.Devices"/> with a stable hash, so the same device always looks the same.
/// Remote actions change in-memory state the way Intune reports it: sync updates the check-in time,
/// lock and wipe show as pending, retire removes the device from management.
/// </summary>
public sealed class DemoDeviceManagement(DemoData data, TimeProvider clock) : IDeviceInventory, IDeviceActions
{
    private static readonly string[] Laptops = ["Lenovo|ThinkPad T14 Gen 6", "Dell|Latitude 7450", "HP|EliteBook 840 G11", "Microsoft|Surface Laptop 7"];

    private readonly Dictionary<string, ManagedDevice> _overrides = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _retired = new(StringComparer.OrdinalIgnoreCase);
    private readonly Lock _lock = new();

    public Task<IReadOnlyList<ManagedDevice>> GetUserDevicesAsync(string userId, CancellationToken cancellationToken = default)
    {
        var details = data.GetDetails(userId);
        IReadOnlyList<ManagedDevice> devices = details is null ? [] : details.Devices.Select(Current).OfType<ManagedDevice>().ToList();
        return Task.FromResult(devices);
    }

    public Task<IReadOnlyList<BitLockerKeyInfo>> GetBitLockerKeysAsync(string entraDeviceId, CancellationToken cancellationToken = default)
    {
        var summary = FindByEntraId(entraDeviceId);
        if (summary is null || !summary.OperatingSystem.StartsWith("Windows", StringComparison.Ordinal))
        {
            return Task.FromResult<IReadOnlyList<BitLockerKeyInfo>>([]);
        }

        var h = Hash(summary.Id);
        var created = (summary.LastSeen ?? DemoNow).AddDays(-(h % 300) - 30);
        var keys = new List<BitLockerKeyInfo> { new(KeyId(summary.Id, 0), "Operating system volume", created) };
        if (h % 4 == 0)
        {
            keys.Add(new(KeyId(summary.Id, 1), "Fixed data volume", created.AddMinutes(12)));
        }

        return Task.FromResult<IReadOnlyList<BitLockerKeyInfo>>(keys);
    }

    public Task<string> GetBitLockerRecoveryKeyAsync(string keyId, CancellationToken cancellationToken = default)
    {
        // Real recovery passwords are eight 6-digit groups, each a multiple of 11. The demo keeps that shape.
        var random = new Random(Hash(keyId));
        var groups = Enumerable.Range(0, 8).Select(_ => (random.Next(0, 65536) * 11).ToString("D6"));
        return Task.FromResult(string.Join('-', groups));
    }

    public Task<LapsCredential?> GetLapsCredentialAsync(string entraDeviceId, CancellationToken cancellationToken = default)
    {
        var summary = FindByEntraId(entraDeviceId);
        if (summary is null || !summary.OperatingSystem.StartsWith("Windows", StringComparison.Ordinal) || Hash(summary.Id) % 10 == 3)
        {
            return Task.FromResult<LapsCredential?>(null);
        }

        const string alphabet = "ABCDEFGHJKLMNPQRSTUVWXYZabcdefghijkmnopqrstuvwxyz23456789!#%+?";
        var random = new Random(Hash(summary.Id + "laps"));
        var password = new string(Enumerable.Range(0, 20).Select(_ => alphabet[random.Next(alphabet.Length)]).ToArray());
        var backedUp = (summary.LastSeen ?? DemoNow).AddDays(-(Hash(summary.Id) % 25));
        return Task.FromResult<LapsCredential?>(new LapsCredential("WinAdmLaps", password, backedUp));
    }

    public Task SyncAsync(string deviceId, CancellationToken cancellationToken = default) =>
        Change(deviceId, d => d with { LastSync = clock.GetUtcNow(), PendingAction = d.PendingAction == "Sync requested" ? null : d.PendingAction });

    public Task RemoteLockAsync(string deviceId, CancellationToken cancellationToken = default) =>
        Change(deviceId, d => d.Platform is DevicePlatform.Windows or DevicePlatform.Other
            ? throw new DirectoryWriteException($"Intune cannot remote-lock {d.OperatingSystem} devices.")
            : d with { PendingAction = "Remote lock sent" });

    public Task WipeAsync(string deviceId, bool keepEnrollmentData, bool keepUserData, CancellationToken cancellationToken = default) =>
        Change(deviceId, d => d.Ownership == DeviceOwnership.Personal
            ? throw new DirectoryWriteException($"{d.DeviceName} is a personal device; Intune only allows retire.")
            : d with { PendingAction = keepUserData ? "Wipe pending (keep user data)" : "Wipe pending" });

    public Task RetireAsync(string deviceId, CancellationToken cancellationToken = default)
    {
        lock (_lock)
        {
            var summaryId = SummaryId(deviceId);
            if (_retired.Contains(summaryId) || !data.Devices.Any(d => d.Id == summaryId))
            {
                throw new DirectoryWriteException("The device is not managed by Intune.");
            }

            _retired.Add(summaryId);
        }

        return Task.CompletedTask;
    }

    private Task Change(string deviceId, Func<ManagedDevice, ManagedDevice> change)
    {
        lock (_lock)
        {
            var summary = data.Devices.FirstOrDefault(d => d.Id == SummaryId(deviceId));
            if (summary is null || Current(summary) is not { } device)
            {
                throw new DirectoryWriteException("The device is not managed by Intune.");
            }

            if (device.PendingAction?.StartsWith("Wipe", StringComparison.Ordinal) == true)
            {
                throw new DirectoryWriteException($"A wipe is already pending on {device.DeviceName}.");
            }

            _overrides[summary.Id] = change(device);
        }

        return Task.CompletedTask;
    }

    private ManagedDevice? Current(DeviceSummary summary)
    {
        lock (_lock)
        {
            if (_retired.Contains(summary.Id))
            {
                return null;
            }

            return _overrides.TryGetValue(summary.Id, out var changed) ? changed : Build(summary);
        }
    }

    private static readonly DateTimeOffset DemoNow = new(2026, 12, 1, 8, 0, 0, TimeSpan.Zero);

    private static ManagedDevice Build(DeviceSummary d)
    {
        var h = Hash(d.Id);
        var os = d.OperatingSystem;
        var platform = os.StartsWith("Windows", StringComparison.Ordinal) ? DevicePlatform.Windows
            : os.StartsWith("iOS", StringComparison.Ordinal) ? DevicePlatform.IOS
            : os.StartsWith("Android", StringComparison.Ordinal) ? DevicePlatform.Android
            : os.StartsWith("macOS", StringComparison.Ordinal) ? DevicePlatform.MacOS
            : DevicePlatform.Other;

        var (manufacturer, model, osVersion, ownership) = platform switch
        {
            DevicePlatform.Windows => (Laptops[h % Laptops.Length].Split('|')[0], Laptops[h % Laptops.Length].Split('|')[1], $"10.0.26100.{4000 + h % 900}", DeviceOwnership.Corporate),
            DevicePlatform.IOS => ("Apple", h % 2 == 0 ? "iPhone 16" : "iPhone 17 Pro", $"26.{h % 3}", h % 3 == 0 ? DeviceOwnership.Personal : DeviceOwnership.Corporate),
            DevicePlatform.Android => ("Samsung", h % 2 == 0 ? "Galaxy S25" : "Galaxy A56", $"16.0.{h % 5}", h % 3 == 0 ? DeviceOwnership.Personal : DeviceOwnership.Corporate),
            _ => ((string?)null, (string?)null, (string?)null, DeviceOwnership.Unknown),
        };

        var compliance = d.Compliant ? ComplianceState.Compliant : h % 3 == 0 ? ComplianceState.InGracePeriod : ComplianceState.NonCompliant;
        var serial = platform == DevicePlatform.Windows ? $"PF{h % 1000000:D6}" : $"F{h % 100000000:D8}";

        return new ManagedDevice(
            Id: "mdm-" + d.Id,
            EntraDeviceId: EntraId(d.Id),
            DeviceName: d.DisplayName,
            Platform: platform,
            OperatingSystem: os,
            OsVersion: osVersion,
            Manufacturer: manufacturer,
            Model: model,
            SerialNumber: serial,
            Ownership: ownership,
            Compliance: compliance,
            Encrypted: platform == DevicePlatform.Windows ? d.Compliant || h % 2 == 0 : true,
            LastSync: d.LastSeen,
            EnrolledAt: (d.LastSeen ?? DemoNow).AddDays(-(h % 500) - 20),
            PrimaryUserUpn: d.PrimaryUserUpn);
    }

    /// <summary>Entra ID keeps BitLocker keys and LAPS passwords after a device is retired from Intune, so retired devices are still found.</summary>
    private DeviceSummary? FindByEntraId(string entraDeviceId) =>
        data.Devices.FirstOrDefault(d => EntraId(d.Id).Equals(entraDeviceId, StringComparison.OrdinalIgnoreCase));

    private static string SummaryId(string deviceId) => deviceId.StartsWith("mdm-", StringComparison.Ordinal) ? deviceId[4..] : deviceId;

    private static string EntraId(string summaryId) => GuidFrom(summaryId + "/entra").ToString();

    private static string KeyId(string summaryId, int n) => GuidFrom($"{summaryId}/bitlocker/{n}").ToString();

    private static Guid GuidFrom(string text)
    {
        var bytes = System.Security.Cryptography.MD5.HashData(System.Text.Encoding.UTF8.GetBytes(text));
        return new Guid(bytes);
    }

    /// <summary>FNV-1a. string.GetHashCode is randomised per process, which would make the demo change between runs.</summary>
    private static int Hash(string text)
    {
        unchecked
        {
            var hash = 2166136261u;
            foreach (var c in text)
            {
                hash = (hash ^ c) * 16777619u;
            }

            return (int)(hash & 0x7FFFFFFF);
        }
    }
}
