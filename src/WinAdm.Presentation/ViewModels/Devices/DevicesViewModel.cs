using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using WinAdm.Core.Abstractions;
using WinAdm.Core.Devices;
using WinAdm.Core.Model;
using WinAdm.Core.Roles;
using WinAdm.Presentation.Dialogs;

namespace WinAdm.Presentation.ViewModels.Devices;

/// <summary>One row in the device list.</summary>
public sealed record DeviceItem(ManagedDevice Device, TimeProvider Clock)
{
    public string Title => Device.DeviceName;

    public string Subtitle => string.Join(" · ", new[] { Device.Manufacturer is null ? null : $"{Device.Manufacturer} {Device.Model}".Trim(), Device.OperatingSystem }.OfType<string>());

    public bool IsCompliant => Device.Compliance == ComplianceState.Compliant;

    public string ComplianceText => DevicesViewModel.Compliance(Device.Compliance);

    public string LastSyncText => $"Last sync {Formatting.Ago(Device.LastSync, Clock)}";

    public IReadOnlyList<LabeledValue> Details =>
    [
        new("Compliance", ComplianceText),
        new("Pending action", Device.PendingAction ?? "None"),
        new("Last sync", Formatting.Ago(Device.LastSync, Clock)),
        new("Operating system", Device.OsVersion is null ? Device.OperatingSystem : $"{Device.OperatingSystem} {Device.OsVersion}"),
        new("Model", Device.Manufacturer is null ? "—" : $"{Device.Manufacturer} {Device.Model}".Trim()),
        new("Serial number", Device.SerialNumber ?? "—"),
        new("Ownership", Device.Ownership.ToString()),
        new("Encrypted", Device.Encrypted switch { true => "Yes", false => "No", null => "Unknown" }),
        new("Enrolled", Device.EnrolledAt?.ToString("yyyy-MM-dd") ?? "—"),
        new("Primary user", Device.PrimaryUserUpn ?? "—"),
        new("Entra device ID", Device.EntraDeviceId ?? "Not registered in Entra ID"),
    ];
}

/// <summary>
/// The user's Intune devices: compliance and details, remote actions (sync, lock, retire, wipe) and the
/// BitLocker keys and LAPS password Entra ID keeps for Windows devices. Every action and every secret read
/// goes through <see cref="OperationRunner"/>, so it is in the change log.
/// </summary>
public sealed partial class DevicesViewModel : ObservableObject
{
    private readonly IDeviceInventory _inventory;
    private readonly IDeviceActions? _actions;
    private readonly OperationRunner _runner;
    private readonly IOperationDialogs _dialogs;
    private readonly ITypedConfirmation _typed;
    private readonly TimeProvider _clock;
    private readonly Session _session;
    private readonly AccessViewModel _access;
    private CancellationTokenSource? _keysCts;

    public DevicesViewModel(
        IDeviceInventory inventory,
        IDeviceActions? actions,
        OperationRunner runner,
        IOperationDialogs dialogs,
        ITypedConfirmation typed,
        TimeProvider clock,
        UserDetails user,
        Session session,
        AccessViewModel? access = null)
    {
        _inventory = inventory;
        _actions = actions;
        _runner = runner;
        _dialogs = dialogs;
        _typed = typed;
        _clock = clock;
        _session = session;
        _access = access ?? AccessViewModel.FullAccess();
        _access.Changed += (_, _) => OnAccessChanged();
        User = user;
    }

    private void OnAccessChanged()
    {
        OnPropertyChanged(string.Empty);
        SyncCommand.NotifyCanExecuteChanged();
        LockCommand.NotifyCanExecuteChanged();
        RetireCommand.NotifyCanExecuteChanged();
        WipeCommand.NotifyCanExecuteChanged();
        ShowBitLockerKeyCommand.NotifyCanExecuteChanged();
        ShowLapsPasswordCommand.NotifyCanExecuteChanged();
    }

    private bool Can(AppPermission permission) => _access.Can(permission);

    public UserDetails User { get; }

    public string Title => $"Devices · {User.Summary.DisplayName}";

    /// <summary>False when the app runs read-only: the device list and secrets are shown, remote actions are hidden.</summary>
    public bool CanManage => _actions is not null && (Can(AppPermission.SyncDevice) || Can(AppPermission.RetireOrWipeDevice));

    /// <summary>Buttons the technician's WinAdm role allows (see docs/roles.md).</summary>
    public bool ShowSync => _actions is not null && Can(AppPermission.SyncDevice);

    public bool ShowRetireWipe => _actions is not null && Can(AppPermission.RetireOrWipeDevice);

    public bool ShowBitLockerKeyButtons => Can(AppPermission.ViewBitLockerKey);

    public bool ShowLapsButton => Can(AppPermission.ViewLapsPassword);

    public ObservableCollection<DeviceItem> Devices { get; } = [];

    public ObservableCollection<BitLockerKeyInfo> BitLockerKeys { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSelection), nameof(ShowsWindowsSecrets), nameof(CanLock))]
    [NotifyCanExecuteChangedFor(nameof(SyncCommand), nameof(LockCommand), nameof(RetireCommand), nameof(WipeCommand), nameof(ShowLapsPasswordCommand))]
    public partial DeviceItem? SelectedDevice { get; set; }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SyncCommand), nameof(LockCommand), nameof(RetireCommand), nameof(WipeCommand), nameof(ShowLapsPasswordCommand), nameof(ShowBitLockerKeyCommand))]
    public partial bool IsBusy { get; private set; }

    [ObservableProperty]
    public partial string StatusText { get; private set; } = string.Empty;

    [ObservableProperty]
    public partial string BitLockerStatus { get; private set; } = string.Empty;

    /// <summary>Wipe option: keep the user's files (Windows "Fresh start"-style reset).</summary>
    [ObservableProperty]
    public partial bool KeepUserData { get; set; }

    /// <summary>Wipe option: keep the enrollment so the device comes back managed after the reset.</summary>
    [ObservableProperty]
    public partial bool KeepEnrollmentData { get; set; }

    public bool HasSelection => SelectedDevice is not null;

    public bool ShowsWindowsSecrets => SelectedDevice?.Device.HasWindowsSecrets == true;

    /// <summary>Intune can lock phones, tablets and Macs, not Windows PCs.</summary>
    public bool CanLock => _actions is not null && Can(AppPermission.LockDevice)
        && SelectedDevice?.Device.Platform is DevicePlatform.IOS or DevicePlatform.Android or DevicePlatform.MacOS;

    /// <summary>The BitLocker key list for the selected device. Exposed so tests can await it.</summary>
    internal Task? PendingKeys { get; private set; }

    [RelayCommand]
    public async Task LoadAsync(CancellationToken cancellationToken = default)
    {
        var selectedId = SelectedDevice?.Device.Id;
        IsBusy = true;
        StatusText = "Loading devices…";
        try
        {
            var devices = await _inventory.GetUserDevicesAsync(User.Summary.Id, cancellationToken);
            Devices.Clear();
            foreach (var d in devices)
            {
                Devices.Add(new DeviceItem(d, _clock));
            }

            SelectedDevice = Devices.FirstOrDefault(d => d.Device.Id == selectedId) ?? Devices.FirstOrDefault();
            StatusText = Summarize(devices);
        }
        catch (OperationCanceledException)
        {
            StatusText = "Cancelled";
        }
        catch (Exception ex)
        {
            StatusText = $"Could not load devices: {ex.Message}";
        }
        finally
        {
            IsBusy = false;
        }
    }

    private static string Summarize(IReadOnlyList<ManagedDevice> devices)
    {
        if (devices.Count == 0)
        {
            return "No devices enrolled in Intune";
        }

        var notCompliant = devices.Count(d => d.Compliance != ComplianceState.Compliant);
        var text = $"{devices.Count} device{(devices.Count == 1 ? "" : "s")} enrolled";
        return notCompliant == 0 ? $"{text} · all compliant" : $"{text} · {notCompliant} not compliant";
    }

    partial void OnSelectedDeviceChanged(DeviceItem? value)
    {
        _keysCts?.Cancel();
        _keysCts = new CancellationTokenSource();
        PendingKeys = LoadKeysAsync(value?.Device, _keysCts.Token);
    }

    private async Task LoadKeysAsync(ManagedDevice? device, CancellationToken cancellationToken)
    {
        BitLockerKeys.Clear();
        BitLockerStatus = string.Empty;
        if (device is not { HasWindowsSecrets: true, EntraDeviceId: { } entraId })
        {
            return;
        }

        try
        {
            var keys = await _inventory.GetBitLockerKeysAsync(entraId, cancellationToken);
            if (cancellationToken.IsCancellationRequested)
            {
                return;
            }

            foreach (var k in keys)
            {
                BitLockerKeys.Add(k);
            }

            BitLockerStatus = keys.Count == 0 ? "No BitLocker recovery keys stored in Entra ID." : string.Empty;
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            BitLockerStatus = $"Could not read BitLocker keys: {ex.Message}";
        }
    }

    private bool CanAct(AppPermission permission) => _actions is not null && SelectedDevice is not null && !IsBusy && Can(permission);

    private bool CanSync() => CanAct(AppPermission.SyncDevice);

    private bool CanLockDevice() => CanAct(AppPermission.LockDevice);

    private bool CanRetireOrWipe() => CanAct(AppPermission.RetireOrWipeDevice);

    [RelayCommand(CanExecute = nameof(CanSync))]
    private Task SyncAsync() => RunActionAsync(new SyncDeviceAction(_actions!, SelectedDevice!.Device), typed: false);

    [RelayCommand(CanExecute = nameof(CanLockDevice))]
    private Task LockAsync() => RunActionAsync(new RemoteLockAction(_actions!, SelectedDevice!.Device), typed: false);

    [RelayCommand(CanExecute = nameof(CanRetireOrWipe))]
    private Task RetireAsync() => RunActionAsync(new RetireDeviceAction(_actions!, SelectedDevice!.Device), typed: true);

    [RelayCommand(CanExecute = nameof(CanRetireOrWipe))]
    private Task WipeAsync() => RunActionAsync(new WipeDeviceAction(_actions!, SelectedDevice!.Device, KeepEnrollmentData, KeepUserData), typed: true);

    /// <summary>Preview, confirm (typing the device name for retire and wipe), run, report, reload.</summary>
    private async Task RunActionAsync(DeviceAction action, bool typed)
    {
        var device = action.Device;
        IsBusy = true;
        try
        {
            if (action.BlockedReason is { } reason)
            {
                await _dialogs.ShowResultAsync(action.Name, reason, succeeded: false);
                return;
            }

            var changes = await action.PreviewAsync();
            var title = $"{action.Name}: {device.DeviceName}";
            var confirmed = typed
                ? await _typed.ConfirmTypedAsync(title, changes, device.DeviceName)
                : await _dialogs.ConfirmAsync(title, changes);
            if (!confirmed)
            {
                return;
            }

            var result = await _runner.RunAsync(action, _session);
            await _dialogs.ShowResultAsync(
                action.Name,
                result.Succeeded
                    ? $"Sent to Intune. {device.DeviceName} carries it out the next time it checks in."
                    : $"Failed: {result.Error}",
                result.Succeeded);
        }
        finally
        {
            IsBusy = false;
        }

        await LoadAsync();
    }

    private bool CanShowKey(BitLockerKeyInfo? key) => key is not null && SelectedDevice is not null && !IsBusy && Can(AppPermission.ViewBitLockerKey);

    [RelayCommand(CanExecute = nameof(CanShowKey))]
    private async Task ShowBitLockerKeyAsync(BitLockerKeyInfo? key)
    {
        var device = SelectedDevice!.Device;
        var operation = new ViewBitLockerKeyOperation(_inventory, device, key!);
        await RunReadAsync(operation, () => operation.RecoveryKey, $"Recovery key ID {ViewBitLockerKeyOperation.ShortId(key!.Id)} for {device.DeviceName} ({key.VolumeType}). This view is recorded in the change log.");
    }

    private bool CanShowLaps() => ShowsWindowsSecrets && !IsBusy && Can(AppPermission.ViewLapsPassword);

    [RelayCommand(CanExecute = nameof(CanShowLaps))]
    private async Task ShowLapsPasswordAsync()
    {
        var device = SelectedDevice!.Device;
        var operation = new ViewLapsPasswordOperation(_inventory, device);
        await RunReadAsync(operation, () => operation.Credential?.Password, () =>
            $"Local admin {operation.Credential!.AccountName} on {device.DeviceName}, backed up {Formatting.Ago(operation.Credential.BackedUpAt, _clock)}. This view is recorded in the change log.");
    }

    private Task RunReadAsync(IOperation operation, Func<string?> secret, string message) => RunReadAsync(operation, secret, () => message);

    private async Task RunReadAsync(IOperation operation, Func<string?> secret, Func<string> message)
    {
        IsBusy = true;
        try
        {
            var result = await _runner.RunAsync(operation, _session);
            if (result.Succeeded)
            {
                await _dialogs.ShowResultAsync(operation.Name, message(), succeeded: true, secret());
            }
            else
            {
                await _dialogs.ShowResultAsync(operation.Name, result.Error ?? "Failed.", succeeded: false);
            }
        }
        finally
        {
            IsBusy = false;
        }
    }

    public static string Compliance(ComplianceState state) => state switch
    {
        ComplianceState.Compliant => "Compliant",
        ComplianceState.NonCompliant => "Not compliant",
        ComplianceState.InGracePeriod => "In grace period",
        _ => "Unknown",
    };
}

/// <summary>Opens the device view for one user. Remote actions are offered only when the app can write.</summary>
public sealed class DevicesViewModelFactory(
    IDeviceInventory inventory,
    OperationRunner runner,
    IOperationDialogs dialogs,
    ITypedConfirmation typed,
    TimeProvider clock,
    IDeviceActions? actions = null,
    AccessViewModel? access = null)
{
    public DevicesViewModel Create(UserDetails user, Session session) =>
        new(inventory, actions, runner, dialogs, typed, clock, user, session, access);
}
