namespace WinAdm.Core.Scheduling;

/// <summary>What a scheduled action does to its user when it comes due.</summary>
public enum ScheduledActionKind
{
    DisableAccount,
    EnableAccount,
    RevokeSessions,
    RemoveLicenses,
    RemoveGroups,
    RunScript,
}

public enum ScheduledActionStatus
{
    Pending,
    Succeeded,
    Failed,
    Cancelled,
}

/// <summary>
/// A change to make later, such as "disable this account on 31 January" or "remove licenses 30 days after offboarding".
/// Kept in a file on the admin's machine; nothing is stored centrally. WinAdm runs due actions while it is open and
/// signed in to the tenant, so an action whose time passed while the app was closed runs at the next sign-in.
/// </summary>
public sealed record ScheduledAction(
    string Id,
    ScheduledActionKind Kind,
    string UserId,
    string UserPrincipalName,
    string UserDisplayName,
    DateTimeOffset DueAt,
    DateTimeOffset CreatedAt,
    string CreatedBy,
    string? ScriptId = null,
    string? ScriptName = null,
    string? Note = null,
    ScheduledActionStatus Status = ScheduledActionStatus.Pending,
    DateTimeOffset? CompletedAt = null,
    string? Result = null)
{
    public string Title => Describe(Kind, ScriptName);

    public bool IsPending => Status == ScheduledActionStatus.Pending;

    public bool IsDue(DateTimeOffset now) => IsPending && DueAt <= now;

    public static string Describe(ScheduledActionKind kind, string? scriptName = null) => kind switch
    {
        ScheduledActionKind.DisableAccount => "Disable account",
        ScheduledActionKind.EnableAccount => "Enable account",
        ScheduledActionKind.RevokeSessions => "Sign out everywhere",
        ScheduledActionKind.RemoveLicenses => "Remove all licenses",
        ScheduledActionKind.RemoveGroups => "Remove from all groups",
        ScheduledActionKind.RunScript => $"Run script: {scriptName ?? "(unknown)"}",
        _ => kind.ToString(),
    };

    /// <summary>Problems that stop the action from being scheduled. Empty when it is valid.</summary>
    public IReadOnlyList<string> Validate(DateTimeOffset now)
    {
        var errors = new List<string>();
        if (DueAt <= now)
        {
            errors.Add("Pick a time in the future.");
        }

        if (Kind == ScheduledActionKind.RunScript && string.IsNullOrWhiteSpace(ScriptId))
        {
            errors.Add("Choose the script to run.");
        }

        if (string.IsNullOrWhiteSpace(UserId))
        {
            errors.Add("Choose a user.");
        }

        return errors;
    }
}
