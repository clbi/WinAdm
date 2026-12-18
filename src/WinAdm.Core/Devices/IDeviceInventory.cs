namespace WinAdm.Core.Devices;

/// <summary>
/// Read access to Intune devices and the secrets Entra ID keeps for them. Live mode reads Microsoft Graph;
/// demo mode serves made-up devices. Secrets are fetched one at a time so each read can be audited.
/// </summary>
public interface IDeviceInventory
{
    /// <summary>The Intune-managed devices whose primary user is <paramref name="userId"/>.</summary>
    Task<IReadOnlyList<ManagedDevice>> GetUserDevicesAsync(string userId, CancellationToken cancellationToken = default);

    /// <summary>BitLocker recovery keys stored for a device, without the key values.</summary>
    Task<IReadOnlyList<BitLockerKeyInfo>> GetBitLockerKeysAsync(string entraDeviceId, CancellationToken cancellationToken = default);

    /// <summary>The 48-digit recovery password for one key.</summary>
    Task<string> GetBitLockerRecoveryKeyAsync(string keyId, CancellationToken cancellationToken = default);

    /// <summary>The newest Windows LAPS password, or null when the device has not backed one up.</summary>
    Task<LapsCredential?> GetLapsCredentialAsync(string entraDeviceId, CancellationToken cancellationToken = default);
}

/// <summary>
/// Remote actions on Intune devices. Each call only asks Intune to send the command; the device carries it out
/// the next time it checks in. Throw <see cref="Abstractions.DirectoryWriteException"/> when an action does not apply.
/// </summary>
public interface IDeviceActions
{
    /// <summary>Asks the device to check in with Intune now.</summary>
    Task SyncAsync(string deviceId, CancellationToken cancellationToken = default);

    /// <summary>Locks the screen. Intune supports this on iOS, iPadOS, Android and macOS, not Windows.</summary>
    Task RemoteLockAsync(string deviceId, CancellationToken cancellationToken = default);

    /// <summary>Removes company data, apps and settings and takes the device out of management. Personal data stays.</summary>
    Task RetireAsync(string deviceId, CancellationToken cancellationToken = default);

    /// <summary>Factory resets the device.</summary>
    Task WipeAsync(string deviceId, bool keepEnrollmentData, bool keepUserData, CancellationToken cancellationToken = default);
}
