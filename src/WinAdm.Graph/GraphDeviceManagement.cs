using System.Net;
using System.Text;
using Microsoft.Graph;
using Microsoft.Graph.DeviceManagement.ManagedDevices.Item.Wipe;
using Microsoft.Graph.Models.ODataErrors;
using Microsoft.Kiota.Abstractions;
using WinAdm.Core.Abstractions;
using WinAdm.Core.Devices;
using GraphComplianceState = Microsoft.Graph.Models.ComplianceState;
using GraphManagedDevice = Microsoft.Graph.Models.ManagedDevice;
using GraphOwnerType = Microsoft.Graph.Models.ManagedDeviceOwnerType;
using ManagedDevice = WinAdm.Core.Devices.ManagedDevice;

namespace WinAdm.Graph;

/// <summary>
/// Intune devices, BitLocker keys and Windows LAPS passwords through Microsoft Graph v1.0 with the technician's
/// delegated token. Scopes and roles are listed under "Intune and devices" in docs/permissions.md.
/// </summary>
public sealed class GraphDeviceManagement(GraphServiceClient graph) : IDeviceInventory, IDeviceActions
{
    /// <summary>Graph requires these headers on BitLocker and LAPS reads, so that the tenant's audit log shows which app read the secret.</summary>
    internal const string ClientName = "WinAdm";

    internal static string ClientVersion { get; } = typeof(GraphDeviceManagement).Assembly.GetName().Version?.ToString() ?? "1.0";

    internal static readonly string[] DeviceFields =
    [
        "id", "azureADDeviceId", "deviceName", "operatingSystem", "osVersion", "manufacturer", "model", "serialNumber",
        "managedDeviceOwnerType", "complianceState", "isEncrypted", "lastSyncDateTime", "enrolledDateTime", "userPrincipalName",
    ];

    public async Task<IReadOnlyList<ManagedDevice>> GetUserDevicesAsync(string userId, CancellationToken cancellationToken = default)
    {
        var result = new List<ManagedDevice>();
        var page = await graph.Users[userId].ManagedDevices.GetAsync(r => r.QueryParameters.Select = DeviceFields, cancellationToken).ConfigureAwait(false);
        while (page is not null)
        {
            result.AddRange((page.Value ?? []).Select(ToDevice));
            if (page.OdataNextLink is not { } next)
            {
                break;
            }

            page = await graph.Users[userId].ManagedDevices.WithUrl(next).GetAsync(cancellationToken: cancellationToken).ConfigureAwait(false);
        }

        return result.OrderBy(d => d.IsMobile).ThenBy(d => d.DeviceName, StringComparer.CurrentCultureIgnoreCase).ToList();
    }

    public async Task<IReadOnlyList<BitLockerKeyInfo>> GetBitLockerKeysAsync(string entraDeviceId, CancellationToken cancellationToken = default)
    {
        var page = await graph.InformationProtection.Bitlocker.RecoveryKeys.GetAsync(
            r =>
            {
                r.QueryParameters.Filter = $"deviceId eq '{Escape(entraDeviceId)}'";
                AddClientHeaders(r.Headers);
            },
            cancellationToken).ConfigureAwait(false);

        return (page?.Value ?? [])
            .Select(k => new BitLockerKeyInfo(k.Id ?? string.Empty, VolumeName(k.VolumeType?.ToString()), k.CreatedDateTime))
            .OrderByDescending(k => k.CreatedAt)
            .ToList();
    }

    public async Task<string> GetBitLockerRecoveryKeyAsync(string keyId, CancellationToken cancellationToken = default)
    {
        var key = await graph.InformationProtection.Bitlocker.RecoveryKeys[keyId].GetAsync(
            r =>
            {
                r.QueryParameters.Select = ["key"];
                AddClientHeaders(r.Headers);
            },
            cancellationToken).ConfigureAwait(false);

        return key?.Key ?? throw new InvalidOperationException("Graph returned the recovery key without its value.");
    }

    public async Task<LapsCredential?> GetLapsCredentialAsync(string entraDeviceId, CancellationToken cancellationToken = default)
    {
        try
        {
            var info = await graph.Directory.DeviceLocalCredentials[entraDeviceId].GetAsync(
                r =>
                {
                    r.QueryParameters.Select = ["credentials"];
                    AddClientHeaders(r.Headers);
                },
                cancellationToken).ConfigureAwait(false);

            var newest = info?.Credentials?.Where(c => c.PasswordBase64 is not null).OrderByDescending(c => c.BackupDateTime).FirstOrDefault();
            return newest is null
                ? null
                : new LapsCredential(newest.AccountName ?? "Administrator", Encoding.UTF8.GetString(Convert.FromBase64String(newest.PasswordBase64!)), newest.BackupDateTime);
        }
        catch (ODataError e) when (e.ResponseStatusCode == (int)HttpStatusCode.NotFound)
        {
            return null;
        }
    }

    public Task SyncAsync(string deviceId, CancellationToken cancellationToken = default) =>
        Send(() => graph.DeviceManagement.ManagedDevices[deviceId].SyncDevice.PostAsync(cancellationToken: cancellationToken));

    public Task RemoteLockAsync(string deviceId, CancellationToken cancellationToken = default) =>
        Send(() => graph.DeviceManagement.ManagedDevices[deviceId].RemoteLock.PostAsync(cancellationToken: cancellationToken));

    public Task RetireAsync(string deviceId, CancellationToken cancellationToken = default) =>
        Send(() => graph.DeviceManagement.ManagedDevices[deviceId].Retire.PostAsync(cancellationToken: cancellationToken));

    public Task WipeAsync(string deviceId, bool keepEnrollmentData, bool keepUserData, CancellationToken cancellationToken = default) =>
        Send(() => graph.DeviceManagement.ManagedDevices[deviceId].Wipe.PostAsync(
            new WipePostRequestBody { KeepEnrollmentData = keepEnrollmentData, KeepUserData = keepUserData },
            cancellationToken: cancellationToken));

    /// <summary>Turns Graph refusals into <see cref="DirectoryWriteException"/> so the operation fails with Graph's own message.</summary>
    private static async Task Send(Func<Task> call)
    {
        try
        {
            await call().ConfigureAwait(false);
        }
        catch (ODataError e) when (e.ResponseStatusCode is >= 400 and < 500)
        {
            var message = e.Error?.Message ?? e.Message;
            throw new DirectoryWriteException(e.ResponseStatusCode == (int)HttpStatusCode.Forbidden
                ? $"Not allowed: {message} Check the Intune role and the DeviceManagementManagedDevices.PrivilegedOperations.All scope."
                : message);
        }
    }

    internal static ManagedDevice ToDevice(GraphManagedDevice d)
    {
        var os = d.OperatingSystem ?? "Unknown";
        var platform = os.ToUpperInvariant() switch
        {
            "WINDOWS" => DevicePlatform.Windows,
            "IOS" or "IPADOS" => DevicePlatform.IOS,
            "ANDROID" => DevicePlatform.Android,
            "MACOS" => DevicePlatform.MacOS,
            _ => DevicePlatform.Other,
        };

        // Intune returns an all-zero id for devices that are not registered in Entra ID.
        var entraId = string.IsNullOrEmpty(d.AzureADDeviceId) || d.AzureADDeviceId == Guid.Empty.ToString() ? null : d.AzureADDeviceId;

        return new ManagedDevice(
            d.Id ?? string.Empty,
            entraId,
            d.DeviceName ?? "(no name)",
            platform,
            os,
            d.OsVersion,
            d.Manufacturer,
            d.Model,
            string.IsNullOrEmpty(d.SerialNumber) ? null : d.SerialNumber,
            d.ManagedDeviceOwnerType switch
            {
                GraphOwnerType.Company => DeviceOwnership.Corporate,
                GraphOwnerType.Personal => DeviceOwnership.Personal,
                _ => DeviceOwnership.Unknown,
            },
            d.ComplianceState switch
            {
                GraphComplianceState.Compliant => ComplianceState.Compliant,
                GraphComplianceState.Noncompliant or GraphComplianceState.Error or GraphComplianceState.Conflict => ComplianceState.NonCompliant,
                GraphComplianceState.InGracePeriod => ComplianceState.InGracePeriod,
                _ => ComplianceState.Unknown,
            },
            d.IsEncrypted,
            d.LastSyncDateTime,
            d.EnrolledDateTime,
            d.UserPrincipalName);
    }

    private static string VolumeName(string? volumeType) => volumeType switch
    {
        "OperatingSystemVolume" => "Operating system volume",
        "FixedDataVolume" => "Fixed data volume",
        "RemovableDataVolume" => "Removable data volume",
        _ => volumeType ?? "Unknown volume",
    };

    private static void AddClientHeaders(RequestHeaders headers)
    {
        headers.Add("ocp-client-name", ClientName);
        headers.Add("ocp-client-version", ClientVersion);
    }

    private static string Escape(string value) => value.Replace("'", "''", StringComparison.Ordinal);
}
