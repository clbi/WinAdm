using WinAdm.Core.Abstractions;
using WinAdm.Core.Offboarding;

namespace WinAdm.Core.Tests.Offboarding;

public class OffboardingPlannerTests
{
    private static readonly OffboardingOptions Everything = new()
    {
        MailboxDelegateUpn = "boss@fab.example",
        AutoReplyMessage = OffboardingOptions.DefaultAutoReply,
        LeaversOu = TestUsers.LeaversOu,
    };

    private static OffboardingPlan Plan(IDirectoryWriter? writer, Model.UserDetails user, OffboardingOptions options) =>
        new OffboardingPlanner(writer ?? new FakeDirectoryWriter()).Plan(user, options);

    [Fact]
    public void Full_plan_runs_steps_in_safe_order()
    {
        var plan = Plan(null, TestUsers.Hybrid(), Everything);

        Assert.Equal(
            [
                OffboardingStepKind.DisableAccount,
                OffboardingStepKind.RevokeSessions,
                OffboardingStepKind.ConvertMailboxToShared,
                OffboardingStepKind.GrantMailboxAccess,
                OffboardingStepKind.SetAutoReply,
                OffboardingStepKind.RemoveGroups,
                OffboardingStepKind.RemoveLicenses,
                OffboardingStepKind.MoveToLeaversOu,
            ],
            plan.Steps.Select(s => s.Kind));
        Assert.Empty(plan.Skipped);
        Assert.True(plan.Steps[0].StopOnFailure);
        Assert.Equal(2 + 2 + 6, plan.ChangeCount);
    }

    [Fact]
    public void Preview_lists_every_change_with_before_and_after()
    {
        var plan = Plan(null, TestUsers.Hybrid(), Everything);
        var changes = plan.Steps.SelectMany(s => s.Changes).ToList();

        Assert.Contains(changes, c => c.What == "Mailbox type" && c.Before == "UserMailbox" && c.After == "SharedMailbox");
        Assert.Contains(changes, c => c.What == "Group membership" && c.Before == "SG-Finance" && c.After is null);
        Assert.Contains(changes, c => c.What == "License" && c.Before == "Microsoft 365 E3");
        Assert.Contains(changes, c => c.What == "Organizational unit"
            && c.Before == "OU=Finance,OU=Users,OU=Fabrikam,DC=corp,DC=fabrikam,DC=example"
            && c.After == TestUsers.LeaversOu);
    }

    [Fact]
    public void Auto_reply_fills_in_name_and_delegate()
    {
        var plan = Plan(null, TestUsers.Hybrid(), Everything);

        var reply = plan.Steps.Single(s => s.Kind == OffboardingStepKind.SetAutoReply).Changes.Single();
        Assert.Contains("Anna Berg no longer works here", reply.After);
        Assert.Contains("boss@fab.example", reply.After);
    }

    [Fact]
    public async Task Planning_writes_nothing()
    {
        var writer = new FakeDirectoryWriter();
        var plan = Plan(writer, TestUsers.Hybrid(), Everything);

        foreach (var step in plan.Steps)
        {
            await step.PreviewAsync();
        }

        Assert.Empty(writer.Calls);
    }

    [Fact]
    public void Cloud_only_user_skips_ou_move()
    {
        var plan = Plan(null, TestUsers.CloudOnly(), Everything);

        Assert.DoesNotContain(plan.Steps, s => s.Kind == OffboardingStepKind.MoveToLeaversOu);
        Assert.Contains(plan.Skipped, s => s.Kind == OffboardingStepKind.MoveToLeaversOu && s.Reason.Contains("Cloud-only"));
    }

    [Fact]
    public void Already_done_steps_are_skipped_so_a_rerun_is_safe()
    {
        var user = TestUsers.Hybrid(enabled: false, mailboxType: "SharedMailbox") with { Groups = [], Licenses = [] };
        user = user with { DistinguishedName = $"CN=Anna Berg,{TestUsers.LeaversOu}" };

        var plan = Plan(null, user, Everything with { MailboxDelegateUpn = null, AutoReplyMessage = null });

        Assert.Equal([OffboardingStepKind.RevokeSessions], plan.Steps.Select(s => s.Kind));
        Assert.Contains(plan.Skipped, s => s.Reason == "Already disabled");
        Assert.Contains(plan.Skipped, s => s.Reason == "Already a shared mailbox");
        Assert.Contains(plan.Skipped, s => s.Reason == "Already in the leavers OU");
    }

    [Fact]
    public void Removing_licenses_without_converting_mailbox_warns()
    {
        var plan = Plan(null, TestUsers.Hybrid(), Everything with { ConvertMailboxToShared = false });

        var licenses = plan.Steps.Single(s => s.Kind == OffboardingStepKind.RemoveLicenses);
        Assert.Contains("30 days", licenses.Warning);
    }

    [Fact]
    public void Moving_a_hybrid_user_warns_about_sync_scope()
    {
        var plan = Plan(null, TestUsers.Hybrid(), Everything);

        Assert.Contains("sync scope", plan.Steps.Single(s => s.Kind == OffboardingStepKind.MoveToLeaversOu).Warning);
    }

    [Theory]
    [InlineData("not-an-upn", null, null, "not a valid user principal name")]
    [InlineData("anna.berg@fab.example", null, null, "cannot be the person who is leaving")]
    [InlineData(null, "Contact {delegate}", null, "no mailbox delegate")]
    [InlineData(null, null, "Leavers", "distinguished name")]
    public void Invalid_options_are_reported(string? delegateUpn, string? autoReply, string? ou, string expected)
    {
        var options = new OffboardingOptions { MailboxDelegateUpn = delegateUpn, AutoReplyMessage = autoReply, LeaversOu = ou };

        var errors = OffboardingPlanner.Validate(TestUsers.Hybrid(), options);

        Assert.Contains(errors, e => e.Contains(expected));
        Assert.Throws<ArgumentException>(() => Plan(null, TestUsers.Hybrid(), options));
    }

    [Theory]
    [InlineData("CN=Anna Berg,OU=Finance,DC=corp", "OU=Finance,DC=corp")]
    [InlineData(@"CN=Berg\, Anna,OU=Finance,DC=corp", "OU=Finance,DC=corp")]
    [InlineData("CN=Lonely", "")]
    public void Parent_ou_handles_escaped_commas(string dn, string expected) =>
        Assert.Equal(expected, OffboardingPlanner.ParentOf(dn));

    [Fact]
    public async Task Step_reports_partial_progress_when_a_change_fails()
    {
        var writer = new FakeDirectoryWriter { FailWhen = c => c.StartsWith("RemoveGroupMember grp-finance", StringComparison.Ordinal) };
        var step = Plan(writer, TestUsers.Hybrid(), Everything).Steps.Single(s => s.Kind == OffboardingStepKind.RemoveGroups);

        var result = await step.ExecuteAsync();

        Assert.False(result.Succeeded);
        Assert.Equal("Finance Team", Assert.Single(result.Applied).Before);
        Assert.Contains("SG-Finance", result.Error);
        Assert.Contains("Simulated failure", result.Error);
    }
}
