using WinAdm.Core.Abstractions;

namespace WinAdm.Core.Devices;

/// <summary>
/// Base for remote actions on one Intune device. Like user quick actions, they preview first and are run
/// (and audited) through <see cref="OperationRunner"/>.
/// </summary>
public abstract class DeviceAction(IDeviceActions actions, ManagedDevice device) : IOperation
{
    protected IDeviceActions Actions { get; } = actions;

    public ManagedDevice Device { get; } = device;

    protected string Target => Device.PrimaryUserUpn is null ? Device.DeviceName : $"{Device.DeviceName} ({Device.PrimaryUserUpn})";

    public abstract string Name { get; }

    /// <summary>Why the action cannot run on this device, or null if it can.</summary>
    public virtual string? BlockedReason => Device.PendingAction is { } pending && pending.StartsWith("Wipe", StringComparison.Ordinal)
        ? $"A wipe is already pending on {Device.DeviceName}."
        : null;

    protected abstract IReadOnlyList<PlannedChange> Plan();

    protected abstract Task ApplyAsync(CancellationToken cancellationToken);

    public Task<IReadOnlyList<PlannedChange>> PreviewAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult(BlockedReason is null ? Plan() : []);

    public async Task<OperationResult> ExecuteAsync(CancellationToken cancellationToken = default)
    {
        if (BlockedReason is { } reason)
        {
            return OperationResult.Failure(reason);
        }

        var plan = Plan();
        try
        {
            await ApplyAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (DirectoryWriteException ex)
        {
            return OperationResult.Failure(ex.Message);
        }

        return OperationResult.Success(plan);
    }
}

public sealed class SyncDeviceAction(IDeviceActions actions, ManagedDevice device) : DeviceAction(actions, device)
{
    public override string Name => "Sync device";

    protected override IReadOnlyList<PlannedChange> Plan() =>
        [new(Target, "Intune check-in", Device.LastSync?.ToString("yyyy-MM-dd HH:mm") ?? "Never", "Requested now")];

    protected override Task ApplyAsync(CancellationToken cancellationToken) => Actions.SyncAsync(Device.Id, cancellationToken);
}

public sealed class RemoteLockAction(IDeviceActions actions, ManagedDevice device) : DeviceAction(actions, device)
{
    public override string Name => "Lock device";

    public override string? BlockedReason => base.BlockedReason ?? (Device.Platform switch
    {
        DevicePlatform.Windows => "Intune cannot remote-lock Windows devices. Use Sign out everywhere on the user instead.",
        DevicePlatform.Other => $"Intune cannot remote-lock {Device.OperatingSystem} devices.",
        _ => null,
    });

    protected override IReadOnlyList<PlannedChange> Plan() => [new(Target, "Screen", "Unlocked", "Locked (user signs in with PIN or passcode)")];

    protected override Task ApplyAsync(CancellationToken cancellationToken) => Actions.RemoteLockAsync(Device.Id, cancellationToken);
}

/// <summary>Removes company data and takes the device out of Intune. The right choice for personal phones.</summary>
public sealed class RetireDeviceAction(IDeviceActions actions, ManagedDevice device) : DeviceAction(actions, device)
{
    public override string Name => "Retire device";

    protected override IReadOnlyList<PlannedChange> Plan() =>
    [
        new(Target, "Company apps, email and Wi-Fi/VPN profiles", "Installed", "Removed"),
        new(Target, "Intune management", "Managed", "Removed"),
        new(Target, "Personal data", "Present", "Kept"),
    ];

    protected override Task ApplyAsync(CancellationToken cancellationToken) => Actions.RetireAsync(Device.Id, cancellationToken);
}

/// <summary>Factory resets the device. Blocked on personal devices, where Retire is the safe option.</summary>
public sealed class WipeDeviceAction(IDeviceActions actions, ManagedDevice device, bool keepEnrollmentData = false, bool keepUserData = false)
    : DeviceAction(actions, device)
{
    public bool KeepEnrollmentData { get; } = keepEnrollmentData;

    public bool KeepUserData { get; } = keepUserData;

    public override string Name => "Wipe device";

    public override string? BlockedReason => base.BlockedReason ?? (Device.Ownership == DeviceOwnership.Personal
        ? $"{Device.DeviceName} is a personal device. Wipe would erase the owner's own data; use Retire to remove company data only."
        : null);

    protected override IReadOnlyList<PlannedChange> Plan() =>
    [
        new(Target, "Device", "In use", "Factory reset"),
        new(Target, "User data", "Present", KeepUserData ? "Kept" : "Erased"),
        new(Target, "Intune enrollment", "Enrolled", KeepEnrollmentData ? "Kept (re-enrolls after reset)" : "Removed"),
    ];

    protected override Task ApplyAsync(CancellationToken cancellationToken) =>
        Actions.WipeAsync(Device.Id, KeepEnrollmentData, KeepUserData, cancellationToken);
}

/// <summary>
/// Reads one BitLocker recovery key. It changes nothing, but runs as an operation so that every look at a key
/// lands in the change log with who and when.
/// </summary>
public sealed class ViewBitLockerKeyOperation(IDeviceInventory inventory, ManagedDevice device, BitLockerKeyInfo key) : IOperation
{
    public string Name => "View BitLocker recovery key";

    /// <summary>The recovery password, set after a successful run. Never written to the log.</summary>
    public string? RecoveryKey { get; private set; }

    private IReadOnlyList<PlannedChange> Plan() =>
        [new(device.DeviceName, "BitLocker recovery key", null, $"Viewed ({key.VolumeType}, key ID {ShortId(key.Id)})")];

    public Task<IReadOnlyList<PlannedChange>> PreviewAsync(CancellationToken cancellationToken = default) => Task.FromResult(Plan());

    public async Task<OperationResult> ExecuteAsync(CancellationToken cancellationToken = default)
    {
        RecoveryKey = await inventory.GetBitLockerRecoveryKeyAsync(key.Id, cancellationToken).ConfigureAwait(false);
        return OperationResult.Success(Plan());
    }

    /// <summary>The first block of the key ID, which is what the BitLocker recovery screen shows.</summary>
    public static string ShortId(string id) => id.Split('-')[0].ToUpperInvariant();
}

/// <summary>Reads the device's local administrator password from Windows LAPS. Audited like a BitLocker key.</summary>
public sealed class ViewLapsPasswordOperation(IDeviceInventory inventory, ManagedDevice device) : IOperation
{
    public string Name => "View local admin password (LAPS)";

    public LapsCredential? Credential { get; private set; }

    private IReadOnlyList<PlannedChange> Plan(string? account) =>
        [new(device.DeviceName, "Local admin password", null, account is null ? "Viewed" : $"Viewed ({account})")];

    public Task<IReadOnlyList<PlannedChange>> PreviewAsync(CancellationToken cancellationToken = default) => Task.FromResult(Plan(null));

    public async Task<OperationResult> ExecuteAsync(CancellationToken cancellationToken = default)
    {
        if (device.EntraDeviceId is null)
        {
            return OperationResult.Failure($"{device.DeviceName} is not joined to Entra ID, so it has no LAPS password there.");
        }

        Credential = await inventory.GetLapsCredentialAsync(device.EntraDeviceId, cancellationToken).ConfigureAwait(false);
        return Credential is null
            ? OperationResult.Failure($"{device.DeviceName} has not backed up a LAPS password to Entra ID.")
            : OperationResult.Success(Plan(Credential.AccountName));
    }
}
