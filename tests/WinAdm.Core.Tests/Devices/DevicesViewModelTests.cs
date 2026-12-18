using WinAdm.Core.Abstractions;
using WinAdm.Core.Devices;
using WinAdm.Core.Model;
using WinAdm.Core.Roles;
using WinAdm.Demo;
using WinAdm.Presentation.Dialogs;
using WinAdm.Presentation.ViewModels;
using WinAdm.Presentation.ViewModels.Devices;

namespace WinAdm.Core.Tests.Devices;

public class DevicesViewModelTests
{
    private sealed class FakeDialogs : IOperationDialogs, ITypedConfirmation
    {
        public bool Answer { get; set; } = true;

        public List<string> Confirmed { get; } = [];

        public List<string> TypedConfirmed { get; } = [];

        public List<(string Title, string Message, bool Succeeded, string? Secret)> Results { get; } = [];

        public Task<bool> ConfirmAsync(string title, IReadOnlyList<PlannedChange> changes)
        {
            Confirmed.Add(title);
            return Task.FromResult(Answer);
        }

        public Task<bool> ConfirmTypedAsync(string title, IReadOnlyList<PlannedChange> changes, string mustType)
        {
            TypedConfirmed.Add(mustType);
            return Task.FromResult(Answer);
        }

        public Task ShowResultAsync(string title, string message, bool succeeded, string? secret = null)
        {
            Results.Add((title, message, succeeded, secret));
            return Task.CompletedTask;
        }
    }

    private static readonly Session Session = new("admin@fabrikam.example", "Admin", "Fabrikam", null, ConnectionMode.Demo);

    private readonly DemoData _data = new();
    private readonly DemoDeviceManagement _devices;
    private readonly FakeDialogs _dialogs = new();
    private readonly InMemoryAuditLog _log = new();

    public DevicesViewModelTests() => _devices = new DemoDeviceManagement(_data, TimeProvider.System);

    private async Task<DevicesViewModel> OpenAsync(Func<UserDetails, bool> predicate, bool canWrite = true, AppRole role = AppRole.Admin)
    {
        var user = _data.Users.Select(u => _data.GetDetails(u.Id)!).First(predicate);
        var factory = new DevicesViewModelFactory(_devices, new OperationRunner(_log, TimeProvider.System), _dialogs, _dialogs, TimeProvider.System,
            canWrite ? _devices : null, new AccessViewModel(new RoleSettings { Default = role }));
        var vm = factory.Create(user, Session);
        await vm.LoadAsync();
        await vm.PendingKeys!;
        return vm;
    }

    private static bool HasPhone(UserDetails u) => u.Devices.Any(d => !d.OperatingSystem.StartsWith("Windows", StringComparison.Ordinal));

    [Fact]
    public async Task Loads_devices_selects_the_first_and_lists_its_bitlocker_keys()
    {
        var vm = await OpenAsync(HasPhone);

        Assert.Equal(2, vm.Devices.Count);
        Assert.Equal(vm.Devices[0], vm.SelectedDevice);
        Assert.Contains("2 devices enrolled", vm.StatusText);
        Assert.True(vm.ShowsWindowsSecrets);
        Assert.NotEmpty(vm.BitLockerKeys);
        Assert.False(vm.CanLock);
    }

    [Fact]
    public async Task Selecting_a_phone_hides_windows_secrets_and_offers_lock()
    {
        var vm = await OpenAsync(HasPhone);

        vm.SelectedDevice = vm.Devices.Single(d => d.Device.IsMobile);
        await vm.PendingKeys!;

        Assert.False(vm.ShowsWindowsSecrets);
        Assert.Empty(vm.BitLockerKeys);
        Assert.True(vm.CanLock);
        Assert.False(vm.ShowLapsPasswordCommand.CanExecute(null));
    }

    [Fact]
    public async Task Showing_a_bitlocker_key_shows_it_once_and_logs_the_view()
    {
        var vm = await OpenAsync(_ => true);

        await vm.ShowBitLockerKeyCommand.ExecuteAsync(vm.BitLockerKeys[0]);

        var result = Assert.Single(_dialogs.Results);
        Assert.True(result.Succeeded);
        Assert.Matches(@"^\d{6}(-\d{6}){7}$", result.Secret);
        Assert.Equal("View BitLocker recovery key", Assert.Single(await _log.ReadAsync()).Operation);
    }

    [Fact]
    public async Task Sync_confirms_runs_audits_and_reloads()
    {
        var vm = await OpenAsync(_ => true);
        var before = vm.SelectedDevice!.Device.LastSync;

        await vm.SyncCommand.ExecuteAsync(null);

        Assert.Single(_dialogs.Confirmed);
        Assert.True(_dialogs.Results.Single().Succeeded);
        Assert.Equal("Sync device", Assert.Single(await _log.ReadAsync()).Operation);
        Assert.NotEqual(before, vm.SelectedDevice!.Device.LastSync);
    }

    [Fact]
    public async Task Wipe_needs_the_device_name_typed_and_does_nothing_when_cancelled()
    {
        var vm = await OpenAsync(_ => true);
        var name = vm.SelectedDevice!.Device.DeviceName;
        _dialogs.Answer = false;

        await vm.WipeCommand.ExecuteAsync(null);

        Assert.Equal([name], _dialogs.TypedConfirmed);
        Assert.Empty(await _log.ReadAsync());
        Assert.Null(vm.SelectedDevice!.Device.PendingAction);
    }

    [Fact]
    public async Task Wipe_with_confirmation_marks_the_device_pending()
    {
        var vm = await OpenAsync(_ => true);

        await vm.WipeCommand.ExecuteAsync(null);

        Assert.Equal("Wipe pending", vm.SelectedDevice!.Device.PendingAction);
        Assert.Equal("Wipe device", Assert.Single(await _log.ReadAsync()).Operation);
    }

    [Fact]
    public async Task Retire_removes_the_device_from_the_list()
    {
        var vm = await OpenAsync(HasPhone);
        var phone = vm.Devices.Single(d => d.Device.IsMobile);
        vm.SelectedDevice = phone;

        await vm.RetireCommand.ExecuteAsync(null);

        Assert.DoesNotContain(vm.Devices, d => d.Device.Id == phone.Device.Id);
        Assert.Single(vm.Devices);
    }

    [Fact]
    public async Task Blocked_actions_explain_why_without_running()
    {
        var vm = await OpenAsync(_ => true);

        await vm.LockCommand.ExecuteAsync(null);

        Assert.Empty(_dialogs.Confirmed);
        Assert.False(_dialogs.Results.Single().Succeeded);
        Assert.Empty(await _log.ReadAsync());
    }

    [Fact]
    public async Task Read_only_mode_shows_devices_and_secrets_but_no_actions()
    {
        var vm = await OpenAsync(_ => true, canWrite: false);

        Assert.False(vm.CanManage);
        Assert.False(vm.SyncCommand.CanExecute(null));
        Assert.False(vm.WipeCommand.CanExecute(null));
        Assert.True(vm.ShowBitLockerKeyCommand.CanExecute(vm.BitLockerKeys[0]));
    }

    [Fact]
    public async Task Service_desk_can_sync_and_read_bitlocker_but_not_wipe_or_read_laps()
    {
        var vm = await OpenAsync(_ => true, role: AppRole.ServiceDesk);

        Assert.True(vm.ShowSync);
        Assert.True(vm.SyncCommand.CanExecute(null));
        Assert.True(vm.ShowBitLockerKeyButtons);
        Assert.False(vm.ShowRetireWipe);
        Assert.False(vm.WipeCommand.CanExecute(null));
        Assert.False(vm.ShowLapsButton);
        Assert.False(vm.ShowLapsPasswordCommand.CanExecute(null));
    }

    [Fact]
    public async Task Reader_sees_devices_but_no_actions_or_secrets()
    {
        var vm = await OpenAsync(_ => true, role: AppRole.Reader);

        Assert.NotEmpty(vm.Devices);
        Assert.False(vm.CanManage);
        Assert.False(vm.SyncCommand.CanExecute(null));
        Assert.False(vm.ShowBitLockerKeyCommand.CanExecute(vm.BitLockerKeys[0]));
    }
}
