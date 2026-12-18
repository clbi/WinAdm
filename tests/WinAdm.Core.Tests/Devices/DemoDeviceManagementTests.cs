using WinAdm.Core.Abstractions;
using WinAdm.Core.Devices;
using WinAdm.Demo;

namespace WinAdm.Core.Tests.Devices;

public class DemoDeviceManagementTests
{
    private readonly DemoData _data = new();
    private readonly DemoDeviceManagement _devices;

    public DemoDeviceManagementTests() => _devices = new DemoDeviceManagement(_data, TimeProvider.System);

    private async Task<ManagedDevice> FirstAsync(Func<ManagedDevice, bool> predicate)
    {
        foreach (var user in _data.Users)
        {
            var match = (await _devices.GetUserDevicesAsync(user.Id)).FirstOrDefault(predicate);
            if (match is not null)
            {
                return match;
            }
        }

        throw new InvalidOperationException("No demo device matches.");
    }

    [Fact]
    public async Task Every_user_device_is_in_intune_with_matching_compliance()
    {
        var user = _data.GetDetails(_data.Users[0].Id)!;
        var devices = await _devices.GetUserDevicesAsync(user.Summary.Id);

        Assert.Equal(user.Devices.Count, devices.Count);
        foreach (var summary in user.Devices)
        {
            var device = devices.Single(d => d.DeviceName == summary.DisplayName);
            Assert.Equal(summary.Compliant, device.Compliance == ComplianceState.Compliant);
            Assert.Equal(user.Summary.UserPrincipalName, device.PrimaryUserUpn);
        }
    }

    [Fact]
    public async Task Devices_look_the_same_every_time()
    {
        var first = await new DemoDeviceManagement(new DemoData(), TimeProvider.System).GetUserDevicesAsync("usr-0007");
        var second = await new DemoDeviceManagement(new DemoData(), TimeProvider.System).GetUserDevicesAsync("usr-0007");

        Assert.Equal(first, second);
    }

    [Fact]
    public async Task Windows_devices_have_bitlocker_keys_in_the_real_format_and_phones_have_none()
    {
        var pc = await FirstAsync(d => d.Platform == DevicePlatform.Windows);
        var phone = await FirstAsync(d => d.IsMobile);

        var keys = await _devices.GetBitLockerKeysAsync(pc.EntraDeviceId!);
        Assert.Contains(keys, k => k.VolumeType == "Operating system volume");
        var key = await _devices.GetBitLockerRecoveryKeyAsync(keys[0].Id);
        Assert.Matches(@"^\d{6}(-\d{6}){7}$", key);

        Assert.Empty(await _devices.GetBitLockerKeysAsync(phone.EntraDeviceId!));
        Assert.Null(await _devices.GetLapsCredentialAsync(phone.EntraDeviceId!));
    }

    [Fact]
    public async Task Most_windows_devices_have_a_laps_password_and_some_do_not()
    {
        var results = new List<LapsCredential?>();
        foreach (var user in _data.Users.Take(60))
        {
            foreach (var d in (await _devices.GetUserDevicesAsync(user.Id)).Where(d => d.Platform == DevicePlatform.Windows))
            {
                results.Add(await _devices.GetLapsCredentialAsync(d.EntraDeviceId!));
            }
        }

        Assert.Contains(results, r => r is null);
        Assert.True(results.Count(r => r is not null) > results.Count / 2);
        Assert.All(results.OfType<LapsCredential>(), c => Assert.Equal(20, c.Password.Length));
    }

    [Fact]
    public async Task Sync_updates_last_check_in()
    {
        var clock = new FixedClock(new DateTimeOffset(2026, 12, 18, 12, 0, 0, TimeSpan.Zero));
        var devices = new DemoDeviceManagement(_data, clock);
        var pc = (await devices.GetUserDevicesAsync("usr-0001")).First();

        await devices.SyncAsync(pc.Id);

        Assert.Equal(clock.Now, (await devices.GetUserDevicesAsync("usr-0001")).Single(d => d.Id == pc.Id).LastSync);
    }

    [Fact]
    public async Task Retire_removes_the_device_from_intune_but_keeps_its_bitlocker_keys()
    {
        var pc = await FirstAsync(d => d.Platform == DevicePlatform.Windows);
        var userId = _data.Users.Single(u => u.UserPrincipalName == pc.PrimaryUserUpn).Id;

        await _devices.RetireAsync(pc.Id);

        Assert.DoesNotContain(await _devices.GetUserDevicesAsync(userId), d => d.Id == pc.Id);
        Assert.NotEmpty(await _devices.GetBitLockerKeysAsync(pc.EntraDeviceId!));
        await Assert.ThrowsAsync<DirectoryWriteException>(() => _devices.SyncAsync(pc.Id));
    }

    [Fact]
    public async Task Wipe_is_pending_and_blocks_further_actions()
    {
        var pc = await FirstAsync(d => d.Platform == DevicePlatform.Windows);

        await _devices.WipeAsync(pc.Id, keepEnrollmentData: false, keepUserData: false);

        var userId = _data.Users.Single(u => u.UserPrincipalName == pc.PrimaryUserUpn).Id;
        Assert.Equal("Wipe pending", (await _devices.GetUserDevicesAsync(userId)).Single(d => d.Id == pc.Id).PendingAction);
        await Assert.ThrowsAsync<DirectoryWriteException>(() => _devices.SyncAsync(pc.Id));
    }

    [Fact]
    public async Task Windows_cannot_be_remote_locked_and_personal_devices_cannot_be_wiped()
    {
        var pc = await FirstAsync(d => d.Platform == DevicePlatform.Windows);
        var personal = await FirstAsync(d => d.Ownership == DeviceOwnership.Personal);

        await Assert.ThrowsAsync<DirectoryWriteException>(() => _devices.RemoteLockAsync(pc.Id));
        await Assert.ThrowsAsync<DirectoryWriteException>(() => _devices.WipeAsync(personal.Id, false, false));
    }

    internal sealed class FixedClock(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Now { get; } = now;

        public override DateTimeOffset GetUtcNow() => Now;
    }
}
