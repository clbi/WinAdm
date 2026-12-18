namespace WinAdm.Core.Devices;

public enum DevicePlatform
{
    Windows,
    MacOS,
    IOS,
    Android,
    Other,
}

public enum ComplianceState
{
    Compliant,
    NonCompliant,
    InGracePeriod,
    Unknown,
}

public enum DeviceOwnership
{
    Corporate,
    Personal,
    Unknown,
}

/// <summary>
/// A device enrolled in Intune. <see cref="Id"/> is the Intune managed device id; <see cref="EntraDeviceId"/>
/// is the device id in Entra ID, which BitLocker keys and LAPS passwords are stored under.
/// </summary>
public sealed record ManagedDevice(
    string Id,
    string? EntraDeviceId,
    string DeviceName,
    DevicePlatform Platform,
    string OperatingSystem,
    string? OsVersion,
    string? Manufacturer,
    string? Model,
    string? SerialNumber,
    DeviceOwnership Ownership,
    ComplianceState Compliance,
    bool? Encrypted,
    DateTimeOffset? LastSync,
    DateTimeOffset? EnrolledAt,
    string? PrimaryUserUpn,
    string? PendingAction = null)
{
    public bool IsMobile => Platform is DevicePlatform.IOS or DevicePlatform.Android;

    /// <summary>BitLocker and Windows LAPS only exist for Windows devices joined to Entra ID.</summary>
    public bool HasWindowsSecrets => Platform == DevicePlatform.Windows && EntraDeviceId is not null;
}

/// <summary>A BitLocker recovery key's metadata. The key itself is read separately, and every read is logged.</summary>
public sealed record BitLockerKeyInfo(string Id, string VolumeType, DateTimeOffset? CreatedAt);

/// <summary>The newest Windows LAPS password backed up for a device.</summary>
public sealed record LapsCredential(string AccountName, string Password, DateTimeOffset? BackedUpAt);
