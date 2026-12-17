using WinAdm.Core.Abstractions;
using WinAdm.Core.Offboarding;
using WinAdm.Demo;
using WinAdm.Presentation.ViewModels;

namespace WinAdm.Core.Tests.Offboarding;

public class OffboardingViewModelTests
{
    private static readonly Session Session = new("admin@fab.example", "Admin", "Fabrikam", null, ConnectionMode.Demo);

    private static (OffboardingViewModel Vm, FakeDirectoryWriter Writer) Create(Model.UserDetails? user = null)
    {
        var writer = new FakeDirectoryWriter();
        var factory = new OffboardingViewModelFactory(writer, new OperationRunner(new InMemoryAuditLog(), TimeProvider.System), new OffboardingDefaults(TestUsers.LeaversOu));
        return (factory.Create(user ?? TestUsers.Hybrid(), Session), writer);
    }

    [Fact]
    public void Starts_on_configure_with_sensible_defaults()
    {
        var (vm, _) = Create();

        Assert.Equal(OffboardingStage.Configure, vm.Stage);
        Assert.True(vm.DisableAccount);
        Assert.True(vm.MoveToLeaversOu);
        Assert.Equal(TestUsers.LeaversOu, vm.LeaversOu);

        // The delegate is ticked but empty, so the admin must choose someone or untick it.
        Assert.False(vm.ReviewCommand.CanExecute(null));
        Assert.Contains(vm.ValidationErrors, e => e.Contains("access to the mailbox"));
    }

    [Fact]
    public void Cloud_only_user_does_not_offer_ou_move()
    {
        var (vm, _) = Create(TestUsers.CloudOnly());

        Assert.False(vm.HasAdAccount);
        Assert.False(vm.MoveToLeaversOu);
        Assert.Null(vm.BuildOptions().LeaversOu);
    }

    [Fact]
    public async Task Configure_review_confirm_run()
    {
        var (vm, writer) = Create();
        var completed = false;
        vm.Completed += (_, _) => completed = true;

        vm.MailboxDelegateUpn = "boss@fab.example";
        Assert.Empty(vm.ValidationErrors);
        vm.ReviewCommand.Execute(null);

        Assert.Equal(OffboardingStage.Review, vm.Stage);
        Assert.Equal(8, vm.Steps.Count);
        Assert.Empty(writer.Calls);
        Assert.False(vm.RunCommand.CanExecute(null));

        vm.Confirmed = true;
        Assert.True(vm.RunCommand.CanExecute(null));
        await vm.RunCommand.ExecuteAsync(null);

        Assert.Equal(OffboardingStage.Done, vm.Stage);
        Assert.True(vm.Succeeded);
        Assert.True(completed);
        Assert.All(vm.Steps, s => Assert.Equal(StepStatus.Succeeded, s.Status));
        Assert.Contains("SetEnabled usr-1 False", writer.Calls);
    }

    [Fact]
    public void Default_reply_follows_the_delegate_choice_but_custom_text_is_kept()
    {
        var (vm, _) = Create();
        Assert.Equal(OffboardingOptions.DefaultAutoReply, vm.AutoReplyMessage);

        vm.GrantMailboxAccess = false;
        Assert.Equal(OffboardingOptions.DefaultAutoReplyWithoutDelegate, vm.AutoReplyMessage);
        Assert.Empty(vm.ValidationErrors);

        vm.AutoReplyMessage = "Custom";
        vm.GrantMailboxAccess = true;
        Assert.Equal("Custom", vm.AutoReplyMessage);
    }

    [Fact]
    public void Back_returns_to_configure_and_clears_confirmation()
    {
        var (vm, _) = Create();
        vm.GrantMailboxAccess = false;
        vm.ReviewCommand.Execute(null);
        vm.Confirmed = true;

        vm.BackCommand.Execute(null);

        Assert.Equal(OffboardingStage.Configure, vm.Stage);
        Assert.False(vm.Confirmed);
        Assert.True(vm.ReviewCommand.CanExecute(null));
    }

    [Fact]
    public void Unticked_steps_show_as_skipped_in_review()
    {
        var (vm, _) = Create();
        vm.GrantMailboxAccess = false;
        vm.RemoveLicenses = false;

        vm.ReviewCommand.Execute(null);

        Assert.Contains("Remove licenses: Not selected", vm.SkippedSteps);
        Assert.Contains(vm.SkippedSteps, s => s.StartsWith("Give a colleague access", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Failure_is_shown_per_step()
    {
        var (vm, writer) = Create();
        writer.FailWhen = c => c.StartsWith("SetEnabled", StringComparison.Ordinal);
        vm.GrantMailboxAccess = false;
        vm.ReviewCommand.Execute(null);
        vm.Confirmed = true;

        await vm.RunCommand.ExecuteAsync(null);

        Assert.False(vm.Succeeded);
        Assert.Equal(StepStatus.Failed, vm.Steps[0].Status);
        Assert.Contains("Simulated failure", vm.Steps[0].Error);
        Assert.Equal("Not run", vm.Steps[1].StatusText);
        Assert.Contains("failed", vm.ResultSummary);
    }

    [Theory]
    [InlineData(null, "x", "License: add x")]
    [InlineData("x", null, "License: remove x")]
    [InlineData("a", "b", "License: a → b")]
    public void Changes_read_as_plain_sentences(string? before, string? after, string expected) =>
        Assert.Equal(expected, OffboardingStepViewModel.Describe(new PlannedChange("u", "License", before, after)));
}
