using WinAdm.Core.Abstractions;
using WinAdm.Core.Model;
using WinAdm.Core.Scripts;

namespace WinAdm.Core.Offboarding;

/// <summary>
/// Turns a user and the admin's choices into an ordered checklist. Nothing is written here;
/// the plan is shown for review and only <see cref="OffboardingExecutor"/> runs it.
/// </summary>
/// <remarks>
/// Order matters: the account is disabled and signed out first so the person loses access straight away,
/// and the mailbox becomes shared before licenses go, because a licensed user mailbox without a license is
/// deleted after 30 days while a shared mailbox needs no license.
/// </remarks>
/// <param name="scriptHost">Runs custom script steps. Without one, script steps are skipped.</param>
public sealed class OffboardingPlanner(IDirectoryWriter writer, IScriptHost? scriptHost = null)
{
    public const string UserMailbox = "UserMailbox";
    public const string SharedMailbox = "SharedMailbox";

    /// <summary>Problems with the options that must be fixed before a plan can be made. Empty when valid.</summary>
    public static IReadOnlyList<string> Validate(UserDetails user, OffboardingOptions options)
    {
        var errors = new List<string>();
        var upn = user.Summary.UserPrincipalName;

        if (!IsBlank(options.MailboxDelegateUpn))
        {
            var delegateUpn = options.MailboxDelegateUpn!.Trim();
            if (!LooksLikeUpn(delegateUpn))
            {
                errors.Add($"\"{delegateUpn}\" is not a valid user principal name.");
            }
            else if (string.Equals(delegateUpn, upn, StringComparison.OrdinalIgnoreCase))
            {
                errors.Add("The mailbox delegate cannot be the person who is leaving.");
            }
        }

        if (!IsBlank(options.AutoReplyMessage)
            && options.AutoReplyMessage!.Contains("{delegate}", StringComparison.Ordinal)
            && IsBlank(options.MailboxDelegateUpn))
        {
            errors.Add("The automatic reply mentions {delegate}, but no mailbox delegate is set.");
        }

        if (!IsBlank(options.LeaversOu) && !LooksLikeOu(options.LeaversOu!.Trim()))
        {
            errors.Add("The leavers OU must be a distinguished name, for example OU=Leavers,DC=corp,DC=example.");
        }

        return errors;
    }

    public OffboardingPlan Plan(UserDetails user, OffboardingOptions options)
    {
        var errors = Validate(user, options);
        if (errors.Count > 0)
        {
            throw new ArgumentException(string.Join(" ", errors), nameof(options));
        }

        var id = user.Summary.Id;
        var upn = user.Summary.UserPrincipalName;
        var inEntra = user.Summary.Source.HasFlag(DirectorySource.EntraId);
        var inAd = user.Summary.Source.HasFlag(DirectorySource.ActiveDirectory);
        var mailbox = user.Mailbox;
        var delegateUpn = IsBlank(options.MailboxDelegateUpn) ? null : options.MailboxDelegateUpn!.Trim();

        var steps = new List<OffboardingStep>();
        var skipped = new List<SkippedStep>();

        void Skip(OffboardingStepKind kind, string title, string reason) => skipped.Add(new SkippedStep(kind, title, reason));

        // 1. Disable sign-in. If this fails nothing else should run: the person would still have access.
        const string disableTitle = "Disable account";
        if (!options.DisableAccount)
        {
            Skip(OffboardingStepKind.DisableAccount, disableTitle, "Not selected");
        }
        else if (!user.Summary.Enabled)
        {
            Skip(OffboardingStepKind.DisableAccount, disableTitle, "Already disabled");
        }
        else
        {
            steps.Add(new OffboardingStep(
                OffboardingStepKind.DisableAccount, disableTitle, upn,
                [new StepAction(new PlannedChange(upn, inAd ? "Account enabled (AD, syncs to Entra)" : "Account enabled", "Yes", "No"),
                    ct => writer.SetEnabledAsync(id, false, ct))],
                stopOnFailure: true));
        }

        // 2. Sign out everywhere.
        const string revokeTitle = "Sign out of all sessions";
        if (!options.RevokeSessions)
        {
            Skip(OffboardingStepKind.RevokeSessions, revokeTitle, "Not selected");
        }
        else if (!inEntra)
        {
            Skip(OffboardingStepKind.RevokeSessions, revokeTitle, "The user has no Entra ID account");
        }
        else
        {
            steps.Add(new OffboardingStep(
                OffboardingStepKind.RevokeSessions, revokeTitle, upn,
                [new StepAction(new PlannedChange(upn, "Refresh tokens and sessions", "Active", "Revoked"),
                    ct => writer.RevokeSessionsAsync(id, ct))]));
        }

        // 3-5. Mailbox.
        const string convertTitle = "Convert mailbox to shared";
        const string delegateTitle = "Give a colleague access to the mailbox";
        const string autoReplyTitle = "Turn on automatic reply";
        if (mailbox is null)
        {
            Skip(OffboardingStepKind.ConvertMailboxToShared, convertTitle, "The user has no mailbox");
            Skip(OffboardingStepKind.GrantMailboxAccess, delegateTitle, "The user has no mailbox");
            Skip(OffboardingStepKind.SetAutoReply, autoReplyTitle, "The user has no mailbox");
        }
        else
        {
            if (!options.ConvertMailboxToShared)
            {
                Skip(OffboardingStepKind.ConvertMailboxToShared, convertTitle, "Not selected");
            }
            else if (mailbox.Type == SharedMailbox)
            {
                Skip(OffboardingStepKind.ConvertMailboxToShared, convertTitle, "Already a shared mailbox");
            }
            else
            {
                steps.Add(new OffboardingStep(
                    OffboardingStepKind.ConvertMailboxToShared, convertTitle, upn,
                    [new StepAction(new PlannedChange(mailbox.PrimarySmtpAddress, "Mailbox type", mailbox.Type, SharedMailbox),
                        ct => writer.SetMailboxTypeAsync(id, MailboxType.SharedMailbox, ct))],
                    warning: "Shared mailboxes over 50 GB, or with an archive or litigation hold, still need a license."));
            }

            if (delegateUpn is null)
            {
                Skip(OffboardingStepKind.GrantMailboxAccess, delegateTitle, "No delegate chosen");
            }
            else
            {
                steps.Add(new OffboardingStep(
                    OffboardingStepKind.GrantMailboxAccess, delegateTitle, upn,
                    [new StepAction(new PlannedChange(mailbox.PrimarySmtpAddress, "Full access", null, delegateUpn),
                        ct => writer.GrantMailboxFullAccessAsync(id, delegateUpn, ct))]));
            }

            if (IsBlank(options.AutoReplyMessage))
            {
                Skip(OffboardingStepKind.SetAutoReply, autoReplyTitle, "No message entered");
            }
            else
            {
                var message = options.AutoReplyMessage!.Trim()
                    .Replace("{name}", user.Summary.DisplayName, StringComparison.Ordinal)
                    .Replace("{delegate}", delegateUpn ?? string.Empty, StringComparison.Ordinal);
                steps.Add(new OffboardingStep(
                    OffboardingStepKind.SetAutoReply, autoReplyTitle, upn,
                    [new StepAction(new PlannedChange(mailbox.PrimarySmtpAddress, "Automatic reply", mailbox.AutoReplyEnabled ? "On" : "Off", message),
                        ct => writer.SetAutoReplyAsync(id, message, ct))]));
            }
        }

        // 6. Groups.
        const string groupsTitle = "Remove from groups";
        if (!options.RemoveGroups)
        {
            Skip(OffboardingStepKind.RemoveGroups, groupsTitle, "Not selected");
        }
        else if (user.Groups.Count == 0)
        {
            Skip(OffboardingStepKind.RemoveGroups, groupsTitle, "Not a member of any group");
        }
        else
        {
            steps.Add(new OffboardingStep(
                OffboardingStepKind.RemoveGroups, $"{groupsTitle} ({user.Groups.Count})", upn,
                user.Groups
                    .OrderBy(g => g.DisplayName, StringComparer.OrdinalIgnoreCase)
                    .Select(g => new StepAction(new PlannedChange(upn, "Group membership", g.DisplayName, null),
                        ct => writer.RemoveGroupMemberAsync(g.Id, id, ct)))
                    .ToList()));
        }

        // 7. Licenses, after the mailbox is shared.
        const string licensesTitle = "Remove licenses";
        if (!options.RemoveLicenses)
        {
            Skip(OffboardingStepKind.RemoveLicenses, licensesTitle, "Not selected");
        }
        else if (user.Licenses.Count == 0)
        {
            Skip(OffboardingStepKind.RemoveLicenses, licensesTitle, "No licenses assigned");
        }
        else
        {
            var mailboxWillBeLost = mailbox is { Type: UserMailbox } && !options.ConvertMailboxToShared;
            steps.Add(new OffboardingStep(
                OffboardingStepKind.RemoveLicenses, $"{licensesTitle} ({user.Licenses.Count})", upn,
                user.Licenses
                    .Select(l => new StepAction(new PlannedChange(upn, "License", l.Name, null),
                        ct => writer.RemoveLicenseAsync(id, l.SkuId, ct)))
                    .ToList(),
                warning: mailboxWillBeLost
                    ? "The mailbox is not converted to shared. Without a license it is deleted after 30 days."
                    : null));
        }

        // 8. Leavers OU, last, since moving out of the sync scope can delete the cloud account.
        const string ouTitle = "Move to leavers OU";
        if (IsBlank(options.LeaversOu))
        {
            Skip(OffboardingStepKind.MoveToLeaversOu, ouTitle, "No leavers OU set");
        }
        else if (!inAd || user.DistinguishedName is null)
        {
            Skip(OffboardingStepKind.MoveToLeaversOu, ouTitle, "Cloud-only user, there is no OU");
        }
        else
        {
            var target = options.LeaversOu!.Trim();
            var current = ParentOf(user.DistinguishedName);
            if (string.Equals(current, target, StringComparison.OrdinalIgnoreCase))
            {
                Skip(OffboardingStepKind.MoveToLeaversOu, ouTitle, "Already in the leavers OU");
            }
            else
            {
                steps.Add(new OffboardingStep(
                    OffboardingStepKind.MoveToLeaversOu, ouTitle, upn,
                    [new StepAction(new PlannedChange(upn, "Organizational unit", current, target),
                        ct => writer.MoveToOrganizationalUnitAsync(id, target, ct))],
                    warning: inEntra
                        ? "If the leavers OU is outside the Entra Connect sync scope, the cloud account is soft-deleted at the next sync."
                        : null));
            }
        }

        // 9. Custom scripts, last, so they see the account as offboarding left it.
        foreach (var script in options.Scripts)
        {
            var title = $"Run script: {script.Name}";
            if (scriptHost is null)
            {
                Skip(OffboardingStepKind.RunScript, title, "Scripts cannot run in this mode");
                continue;
            }

            var run = new RunScriptOperation(scriptHost, script, ScriptContext.For(user.Summary, ScriptTrigger.Offboarding));
            steps.Add(new OffboardingStep(OffboardingStepKind.RunScript, title, upn, [new StepAction(run.Change, run.RunOrThrowAsync)]));
        }

        return new OffboardingPlan(id, upn, user.Summary.DisplayName, steps, skipped);
    }

    /// <summary>The OU part of a distinguished name: everything after the first unescaped comma.</summary>
    public static string ParentOf(string distinguishedName)
    {
        for (var i = 0; i < distinguishedName.Length; i++)
        {
            if (distinguishedName[i] == '\\')
            {
                i++;
            }
            else if (distinguishedName[i] == ',')
            {
                return distinguishedName[(i + 1)..].TrimStart();
            }
        }

        return string.Empty;
    }

    private static bool IsBlank(string? value) => string.IsNullOrWhiteSpace(value);

    private static bool LooksLikeUpn(string value)
    {
        var at = value.IndexOf('@', StringComparison.Ordinal);
        return at > 0 && at < value.Length - 1 && value.IndexOf('@', at + 1) < 0 && !value.Any(char.IsWhiteSpace);
    }

    private static bool LooksLikeOu(string value) =>
        value.StartsWith("OU=", StringComparison.OrdinalIgnoreCase) && value.Contains("DC=", StringComparison.OrdinalIgnoreCase);
}
