using WinAdm.Core.Abstractions;
using WinAdm.Core.Offboarding;
using WinAdm.Demo;

namespace WinAdm.Core.Tests.Offboarding;

/// <summary>Full offboarding against the in-memory demo backend, the same wiring the app uses in demo mode.</summary>
public class DemoOffboardingTests
{
    private static readonly Session Session = new("admin@fabrikam.example", "Admin", DemoData.TenantName, DemoData.ForestName, ConnectionMode.Demo);

    [Fact]
    public async Task Offboarding_a_hybrid_user_leaves_nothing_behind_and_a_rerun_has_little_left()
    {
        var data = new DemoData();
        var writer = new DemoDirectoryWriter(data, TimeProvider.System);
        var user = data.Users
            .Select(u => data.GetDetails(u.Id)!)
            .First(d => d.Summary.Enabled && d.DistinguishedName is not null && d.Mailbox is { Type: "UserMailbox" });
        var colleague = data.Users.First(u => u.Id != user.Summary.Id).UserPrincipalName;
        var log = new InMemoryAuditLog();
        var options = new OffboardingOptions
        {
            MailboxDelegateUpn = colleague,
            AutoReplyMessage = OffboardingOptions.DefaultAutoReply,
            LeaversOu = DemoData.LeaversOu,
        };

        var plan = new OffboardingPlanner(writer).Plan(user, options);
        var outcomes = await new OffboardingExecutor(new OperationRunner(log, TimeProvider.System)).RunAsync(plan, Session);

        Assert.All(outcomes, o => Assert.True(o.Status == StepStatus.Succeeded, $"{o.Step.Title}: {o.Error}"));
        var after = data.GetDetails(user.Summary.Id)!;
        Assert.False(after.Summary.Enabled);
        Assert.NotNull(writer.SessionsRevokedAt(user.Summary.Id));
        Assert.Equal("SharedMailbox", after.Mailbox!.Type);
        Assert.True(after.Mailbox.AutoReplyEnabled);
        Assert.Contains(colleague, writer.MailboxDelegates(user.Summary.Id));
        Assert.Empty(after.Groups);
        Assert.Empty(after.Licenses);
        Assert.EndsWith("," + DemoData.LeaversOu, after.DistinguishedName);
        Assert.Equal(plan.Steps.Count, (await log.ReadAsync()).Count);

        // Running again only re-does what cannot be detected as done.
        var rerun = new OffboardingPlanner(writer).Plan(after, options with { MailboxDelegateUpn = null, AutoReplyMessage = null });
        Assert.Equal([OffboardingStepKind.RevokeSessions], rerun.Steps.Select(s => s.Kind));
    }
}
