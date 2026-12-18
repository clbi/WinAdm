using System.Net;
using System.Text;
using WinAdm.Core.Abstractions;
using WinAdm.Core.Devices;

namespace WinAdm.Graph.Tests;

public class GraphDeviceManagementTests
{
    private const string Devices = """
        { "value": [
            { "id": "m2", "azureADDeviceId": "00000000-0000-0000-0000-000000000000", "deviceName": "Anna's iPhone", "operatingSystem": "iOS",
              "osVersion": "26.1", "manufacturer": "Apple", "model": "iPhone 16", "managedDeviceOwnerType": "personal",
              "complianceState": "noncompliant", "isEncrypted": true, "lastSyncDateTime": "2026-12-17T08:00:00Z", "userPrincipalName": "anna@contoso.com" },
            { "id": "m1", "azureADDeviceId": "e1", "deviceName": "LAPTOP-01", "operatingSystem": "Windows", "osVersion": "10.0.26100.4652",
              "manufacturer": "Lenovo", "model": "ThinkPad T14", "serialNumber": "PF123456", "managedDeviceOwnerType": "company",
              "complianceState": "compliant", "isEncrypted": true, "lastSyncDateTime": "2026-12-18T07:00:00Z",
              "enrolledDateTime": "2025-03-01T10:00:00Z", "userPrincipalName": "anna@contoso.com" }
          ] }
        """;

    private const string Keys = """
        { "value": [
            { "id": "b7e2c4a1-0000-4000-8000-000000000001", "createdDateTime": "2026-01-10T09:00:00Z", "volumeType": "operatingSystemVolume", "deviceId": "e1" },
            { "id": "c9f0d3b2-0000-4000-8000-000000000002", "createdDateTime": "2026-02-10T09:00:00Z", "volumeType": "fixedDataVolume", "deviceId": "e1" }
          ] }
        """;

    private static readonly string LapsPassword = "Xy7!pQ2#rT9w";

    private static string Laps => $$"""
        { "id": "e1", "credentials": [
            { "accountName": "OldAdmin", "passwordBase64": "{{Convert.ToBase64String(Encoding.UTF8.GetBytes("old"))}}", "backupDateTime": "2026-11-01T00:00:00Z" },
            { "accountName": "LapsAdmin", "passwordBase64": "{{Convert.ToBase64String(Encoding.UTF8.GetBytes(LapsPassword))}}", "backupDateTime": "2026-12-01T00:00:00Z" }
          ] }
        """;

    [Fact]
    public async Task Reads_the_users_managed_devices_and_maps_them()
    {
        var handler = new FakeGraphHandler().On("/v1.0/users/u1/managedDevices", Devices);
        var devices = await new GraphDeviceManagement(FakeGraph.Client(handler)).GetUserDevicesAsync("u1");

        Assert.Equal(["LAPTOP-01", "Anna's iPhone"], devices.Select(d => d.DeviceName));
        var pc = devices[0];
        Assert.Equal(DevicePlatform.Windows, pc.Platform);
        Assert.Equal(ComplianceState.Compliant, pc.Compliance);
        Assert.Equal(DeviceOwnership.Corporate, pc.Ownership);
        Assert.Equal("e1", pc.EntraDeviceId);
        Assert.True(pc.HasWindowsSecrets);

        var phone = devices[1];
        Assert.Equal(DevicePlatform.IOS, phone.Platform);
        Assert.Equal(ComplianceState.NonCompliant, phone.Compliance);
        Assert.Equal(DeviceOwnership.Personal, phone.Ownership);
        Assert.Null(phone.EntraDeviceId);

        Assert.Contains("$select=", Uri.UnescapeDataString(handler.Requests[0].RequestUri!.Query));
    }

    [Fact]
    public async Task Lists_bitlocker_keys_by_device_with_the_required_client_headers()
    {
        var handler = new FakeGraphHandler().On("/v1.0/informationProtection/bitlocker/recoveryKeys", Keys);
        var keys = await new GraphDeviceManagement(FakeGraph.Client(handler)).GetBitLockerKeysAsync("e1");

        Assert.Equal(["Fixed data volume", "Operating system volume"], keys.Select(k => k.VolumeType));
        var request = Assert.Single(handler.Requests);
        Assert.Contains("deviceId eq 'e1'", Uri.UnescapeDataString(request.RequestUri!.Query));
        Assert.Equal("WinAdm", request.Headers.GetValues("ocp-client-name").Single());
        Assert.True(request.Headers.Contains("ocp-client-version"));
    }

    [Fact]
    public async Task Reads_one_recovery_key_by_selecting_key()
    {
        var handler = new FakeGraphHandler().On(
            "/v1.0/informationProtection/bitlocker/recoveryKeys/k1?select=key",
            """{ "id": "k1", "key": "111111-222222-333333-444444-555555-666666-777777-888888" }""");

        var key = await new GraphDeviceManagement(FakeGraph.Client(handler)).GetBitLockerRecoveryKeyAsync("k1");

        Assert.Equal("111111-222222-333333-444444-555555-666666-777777-888888", key);
    }

    [Fact]
    public async Task Decodes_the_newest_laps_password()
    {
        var handler = new FakeGraphHandler().On("/v1.0/directory/deviceLocalCredentials/e1", Laps);

        var credential = await new GraphDeviceManagement(FakeGraph.Client(handler)).GetLapsCredentialAsync("e1");

        Assert.Equal("LapsAdmin", credential!.AccountName);
        Assert.Equal(LapsPassword, credential.Password);
        Assert.Equal("WinAdm", handler.Requests[0].Headers.GetValues("ocp-client-name").Single());
    }

    [Fact]
    public async Task Missing_laps_backup_is_null()
    {
        var handler = new FakeGraphHandler().NotFound("/v1.0/directory/deviceLocalCredentials/e1");

        Assert.Null(await new GraphDeviceManagement(FakeGraph.Client(handler)).GetLapsCredentialAsync("e1"));
    }

    [Theory]
    [InlineData("sync", "syncDevice")]
    [InlineData("lock", "remoteLock")]
    [InlineData("retire", "retire")]
    public async Task Remote_actions_post_to_the_managed_device(string action, string segment)
    {
        var path = $"/v1.0/deviceManagement/managedDevices/m1/{segment}";
        var handler = new FakeGraphHandler().On(path, "", HttpStatusCode.NoContent);
        var graph = new GraphDeviceManagement(FakeGraph.Client(handler));

        await (action switch
        {
            "sync" => graph.SyncAsync("m1"),
            "lock" => graph.RemoteLockAsync("m1"),
            _ => graph.RetireAsync("m1"),
        });

        var request = Assert.Single(handler.Requests);
        Assert.Equal(HttpMethod.Post, request.Method);
        Assert.Equal(path, request.RequestUri!.AbsolutePath);
    }

    [Fact]
    public async Task Wipe_sends_the_keep_options()
    {
        var handler = new FakeGraphHandler().On("/v1.0/deviceManagement/managedDevices/m1/wipe", "", HttpStatusCode.NoContent);
        string? body = null;
        handler.OnRequest = r => body = r.Content?.ReadAsStringAsync().GetAwaiter().GetResult();

        await new GraphDeviceManagement(FakeGraph.Client(handler)).WipeAsync("m1", keepEnrollmentData: true, keepUserData: false);

        Assert.Contains("\"keepEnrollmentData\":true", body);
        Assert.Contains("\"keepUserData\":false", body);
    }

    [Fact]
    public async Task Refused_action_becomes_a_write_exception_with_graphs_message()
    {
        var handler = new FakeGraphHandler().Forbidden("/v1.0/deviceManagement/managedDevices/m1/syncDevice");

        var ex = await Assert.ThrowsAsync<DirectoryWriteException>(() => new GraphDeviceManagement(FakeGraph.Client(handler)).SyncAsync("m1"));

        Assert.Contains("Insufficient privileges", ex.Message);
    }
}
