using WinAdm.Core.Scripts;

namespace WinAdm.Core.Offboarding;

/// <summary>
/// What the admin chose on the first page of the offboarding wizard.
/// A step that is switched off, or whose value is empty, is left out of the plan.
/// </summary>
public sealed record OffboardingOptions
{
    public bool DisableAccount { get; init; } = true;

    public bool RevokeSessions { get; init; } = true;

    public bool ConvertMailboxToShared { get; init; } = true;

    /// <summary>Who gets full access to the mailbox. Null or empty skips the step.</summary>
    public string? MailboxDelegateUpn { get; init; }

    /// <summary>
    /// Automatic reply to turn on. Null or empty skips the step.
    /// <c>{name}</c> and <c>{delegate}</c> are replaced with the user's display name and the delegate's UPN.
    /// </summary>
    public string? AutoReplyMessage { get; init; }

    public bool RemoveGroups { get; init; } = true;

    public bool RemoveLicenses { get; init; } = true;

    /// <summary>Distinguished name of the leavers OU. Null or empty skips the step.</summary>
    public string? LeaversOu { get; init; }

    /// <summary>Custom scripts to run last, one step each, in this order.</summary>
    public IReadOnlyList<CustomScript> Scripts { get; init; } = [];

    public const string DefaultAutoReply =
        "Thank you for your email. {name} no longer works here. For assistance, please contact {delegate}.";

    /// <summary>Used instead of <see cref="DefaultAutoReply"/> when nobody takes over the mailbox.</summary>
    public const string DefaultAutoReplyWithoutDelegate =
        "Thank you for your email. {name} no longer works here.";
}
