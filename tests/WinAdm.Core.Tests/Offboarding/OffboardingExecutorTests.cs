using WinAdm.Core.Abstractions;
using WinAdm.Core.Offboarding;
using WinAdm.Demo;

namespace WinAdm.Core.Tests.Offboarding;

public class OffboardingExecutorTests
{
    private static readonly Session Session = new("admin@fab.example", "Admin", "Fabrikam", null, ConnectionMode.Demo);

    private static readonly OffboardingOptions Everything = new()
    {
        MailboxDelegateUpn = "boss@fab.example",
        AutoReplyMessage = "Gone",
        LeaversOu = TestUsers.LeaversOu,
    };

    private static (OffboardingExecutor Executor, InMemoryAuditLog Log) Create()
    {
        var log = new InMemoryAuditLog();
        return (new OffboardingExecutor(new OperationRunner(log, TimeProvider.System)), log);
    }

    [Fact]
    public async Task Runs_every_step_in_order_and_audits_each()
    {
        var writer = new FakeDirectoryWriter();
        var plan = new OffboardingPlanner(writer).Plan(TestUsers.Hybrid(), Everything);
        var (executor, log) = Create();

        var outcomes = await executor.RunAsync(plan, Session);

        Assert.All(outcomes, o => Assert.Equal(StepStatus.Succeeded, o.Status));
        Assert.Equal(
            [
                "SetEnabled usr-1 False",
                "RevokeSessions usr-1",
                "SetMailboxType usr-1 SharedMailbox",
                "GrantMailboxFullAccess usr-1 boss@fab.example",
                "SetAutoReply usr-1 Gone",
                "RemoveGroupMember m365-finance usr-1",
                "RemoveGroupMember grp-finance usr-1",
                "RemoveLicense usr-1 sku-e3",
                "RemoveLicense usr-1 sku-ems",
                $"MoveToOU usr-1 {TestUsers.LeaversOu}",
            ],
            writer.Calls);

        var entries = await log.ReadAsync();
        Assert.Equal(plan.Steps.Count, entries.Count);
        Assert.All(entries, e => Assert.StartsWith("Offboarding: ", e.Operation));
        Assert.Equal(plan.ChangeCount, entries.Sum(e => e.Changes.Count));
    }

    [Fact]
    public async Task Failed_disable_stops_everything_else()
    {
        var writer = new FakeDirectoryWriter { FailWhen = c => c.StartsWith("SetEnabled", StringComparison.Ordinal) };
        var plan = new OffboardingPlanner(writer).Plan(TestUsers.Hybrid(), Everything);
        var (executor, log) = Create();

        var outcomes = await executor.RunAsync(plan, Session);

        Assert.Equal(StepStatus.Failed, outcomes[0].Status);
        Assert.All(outcomes.Skip(1), o => Assert.Equal(StepStatus.NotRun, o.Status));
        Assert.Empty(writer.Calls);
        Assert.False(Assert.Single(await log.ReadAsync()).Succeeded);
    }

    [Fact]
    public async Task Other_failures_do_not_stop_later_steps()
    {
        var writer = new FakeDirectoryWriter { FailWhen = c => c.StartsWith("SetMailboxType", StringComparison.Ordinal) };
        var plan = new OffboardingPlanner(writer).Plan(TestUsers.Hybrid(), Everything);
        var (executor, _) = Create();

        var outcomes = await executor.RunAsync(plan, Session);

        Assert.Equal(StepStatus.Failed, outcomes.Single(o => o.Step.Kind == OffboardingStepKind.ConvertMailboxToShared).Status);
        Assert.Equal(StepStatus.Succeeded, outcomes.Single(o => o.Step.Kind == OffboardingStepKind.MoveToLeaversOu).Status);
    }

    [Fact]
    public async Task Progress_reports_running_then_result_for_each_step()
    {
        var plan = new OffboardingPlanner(new FakeDirectoryWriter()).Plan(TestUsers.Hybrid(), Everything);
        var (executor, _) = Create();
        var seen = new List<(int, StepStatus)>();

        await executor.RunAsync(plan, Session, (i, o) => seen.Add((i, o.Status)));

        var expected = Enumerable.Range(0, plan.Steps.Count).SelectMany(i => new[] { (i, StepStatus.Running), (i, StepStatus.Succeeded) });
        Assert.Equal(expected, seen);
    }
}
