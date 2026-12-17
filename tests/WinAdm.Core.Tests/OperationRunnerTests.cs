using WinAdm.Core.Abstractions;
using WinAdm.Demo;

namespace WinAdm.Core.Tests;

public class OperationRunnerTests
{
    private static readonly Session Session = new("admin@fab.example", "Admin", "Fabrikam", null, ConnectionMode.Demo);

    private sealed class FakeOperation(Func<OperationResult> run) : IOperation
    {
        public string Name => "Test operation";

        public Task<IReadOnlyList<PlannedChange>> PreviewAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<PlannedChange>>([]);

        public Task<OperationResult> ExecuteAsync(CancellationToken cancellationToken = default) => Task.FromResult(run());
    }

    [Fact]
    public async Task Successful_operation_is_logged_with_its_changes()
    {
        var log = new InMemoryAuditLog();
        var change = new PlannedChange("anna@fab.example", "accountEnabled", "true", "false");
        var runner = new OperationRunner(log, TimeProvider.System);

        var result = await runner.RunAsync(new FakeOperation(() => OperationResult.Success([change])), Session);

        Assert.True(result.Succeeded);
        var entry = Assert.Single(await log.ReadAsync());
        Assert.Equal("admin@fab.example", entry.Actor);
        Assert.Equal([change], entry.Changes);
    }

    [Fact]
    public async Task Exception_becomes_a_logged_failure()
    {
        var log = new InMemoryAuditLog();
        var runner = new OperationRunner(log, TimeProvider.System);

        var result = await runner.RunAsync(new FakeOperation(() => throw new InvalidOperationException("boom")), Session);

        Assert.False(result.Succeeded);
        var entry = Assert.Single(await log.ReadAsync());
        Assert.False(entry.Succeeded);
        Assert.Equal("boom", entry.Error);
    }
}
