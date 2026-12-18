using WinAdm.Core.Abstractions;
using WinAdm.Core.Devices;
using WinAdm.Demo;

namespace WinAdm.Core.Tests.Devices;

public class DeviceOperationsTests
{
    private static readonly Session Session = new("admin@fabrikam.example", "Admin", "Fabrikam", null, ConnectionMode.Demo);

    private readonly DemoDeviceManagement _devices = new(new DemoData(), TimeProvider.System);
    private readonly InMemoryAuditLog _log = new();

    private OperationRunner Runner => new(_log, TimeProvider.System);

    private static ManagedDevice Device(DevicePlatform platform, DeviceOwnership ownership = DeviceOwnership.Corporate, string? pending = null) =>
        new("mdm-1", "entra-1", "FAB-PC-0001", platform, platform.ToString(), null, null, null, null, ownership,
            ComplianceState.Compliant, true, null, null, "anna@fabrikam.example", pending);

    [Fact]
    public async Task Wipe_is_blocked_on_personal_devices()
    {
        var action = new WipeDeviceAction(_devices, Device(DevicePlatform.IOS, DeviceOwnership.Personal));

        Assert.Contains("Retire", action.BlockedReason);
        Assert.Empty(await action.PreviewAsync());
        Assert.False((await action.ExecuteAsync()).Succeeded);
    }

    [Fact]
    public void Lock_is_blocked_on_windows_and_allowed_on_phones()
    {
        Assert.NotNull(new RemoteLockAction(_devices, Device(DevicePlatform.Windows)).BlockedReason);
        Assert.Null(new RemoteLockAction(_devices, Device(DevicePlatform.Android)).BlockedReason);
    }

    [Fact]
    public void Nothing_runs_on_a_device_that_is_being_wiped()
    {
        var device = Device(DevicePlatform.IOS, pending: "Wipe pending");

        Assert.NotNull(new SyncDeviceAction(_devices, device).BlockedReason);
        Assert.NotNull(new RetireDeviceAction(_devices, device).BlockedReason);
    }

    [Fact]
    public async Task Wipe_preview_shows_the_chosen_options()
    {
        var changes = await new WipeDeviceAction(_devices, Device(DevicePlatform.Windows), keepEnrollmentData: true, keepUserData: true).PreviewAsync();

        Assert.Contains(changes, c => c.What == "User data" && c.After == "Kept");
        Assert.Contains(changes, c => c.What == "Intune enrollment" && c.After!.StartsWith("Kept", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Viewing_a_bitlocker_key_is_audited_without_the_key()
    {
        var pc = (await _devices.GetUserDevicesAsync("usr-0001")).First(d => d.Platform == DevicePlatform.Windows);
        var key = (await _devices.GetBitLockerKeysAsync(pc.EntraDeviceId!))[0];
        var operation = new ViewBitLockerKeyOperation(_devices, pc, key);

        var result = await Runner.RunAsync(operation, Session);

        Assert.True(result.Succeeded);
        Assert.NotNull(operation.RecoveryKey);
        var entry = Assert.Single(await _log.ReadAsync());
        Assert.Equal("View BitLocker recovery key", entry.Operation);
        Assert.Equal("admin@fabrikam.example", entry.Actor);
        Assert.DoesNotContain(entry.Changes, c => (c.After ?? "").Contains(operation.RecoveryKey!, StringComparison.Ordinal));
        Assert.Contains(entry.Changes, c => c.After!.Contains(ViewBitLockerKeyOperation.ShortId(key.Id), StringComparison.Ordinal));
    }

    [Fact]
    public async Task Viewing_a_missing_laps_password_fails_and_is_still_audited()
    {
        var phone = Device(DevicePlatform.Windows) with { EntraDeviceId = "not-a-device" };

        var result = await Runner.RunAsync(new ViewLapsPasswordOperation(_devices, phone), Session);

        Assert.False(result.Succeeded);
        Assert.False(Assert.Single(await _log.ReadAsync()).Succeeded);
    }
}
