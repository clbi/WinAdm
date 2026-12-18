namespace WinAdm.Core.Scripts;

/// <summary>
/// A PowerShell script the admin wrote, kept on their machine and run as a step in onboarding, offboarding
/// or a scheduled action. The script reads the user it runs for from <c>$WinAdm</c> (see <see cref="ScriptContext"/>).
/// </summary>
public sealed record CustomScript(
    string Id,
    string Name,
    string? Description,
    string Content,
    int TimeoutSeconds = CustomScript.DefaultTimeoutSeconds)
{
    public const int DefaultTimeoutSeconds = 300;
    public const int MaxTimeoutSeconds = 3600;

    public static CustomScript CreateNew(string name) => new(
        Guid.NewGuid().ToString("N"),
        name,
        null,
        "# $WinAdm.UserPrincipalName, $WinAdm.DisplayName, $WinAdm.Mail, $WinAdm.SamAccountName and $WinAdm.UserId\n" +
        "# describe the user this step runs for. Write-Output goes to the result; throw or exit 1 to fail the step.\n" +
        "Write-Output \"Running for $($WinAdm.UserPrincipalName)\"\n");

    /// <summary>Problems that stop the script from being saved. Empty when it is valid.</summary>
    public IReadOnlyList<string> Validate()
    {
        var errors = new List<string>();
        if (string.IsNullOrWhiteSpace(Name))
        {
            errors.Add("The script needs a name.");
        }

        if (string.IsNullOrWhiteSpace(Content))
        {
            errors.Add("The script is empty.");
        }

        if (TimeoutSeconds is < 1 or > MaxTimeoutSeconds)
        {
            errors.Add($"The timeout must be between 1 and {MaxTimeoutSeconds} seconds.");
        }

        return errors;
    }
}

/// <summary>Why a script runs. Passed to the script as <c>$WinAdm.Trigger</c>.</summary>
public enum ScriptTrigger
{
    Onboarding,
    Offboarding,
    Scheduled,
}

/// <summary>The user a script runs for, and why. Every value reaches the script as data, never as code.</summary>
public sealed record ScriptContext(
    string UserId,
    string UserPrincipalName,
    string DisplayName,
    string? Mail,
    string? SamAccountName,
    ScriptTrigger Trigger)
{
    /// <summary>The variables the script sees, as <c>$WinAdm.&lt;Name&gt;</c> and as <c>WINADM_&lt;NAME&gt;</c> environment variables.</summary>
    public IReadOnlyDictionary<string, string> Variables => new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["UserId"] = UserId,
        ["UserPrincipalName"] = UserPrincipalName,
        ["DisplayName"] = DisplayName,
        ["Mail"] = Mail ?? string.Empty,
        ["SamAccountName"] = SamAccountName ?? string.Empty,
        ["Trigger"] = Trigger.ToString(),
    };

    public static ScriptContext For(Model.UserSummary user, ScriptTrigger trigger) =>
        new(user.Id, user.UserPrincipalName, user.DisplayName, user.Mail, user.SamAccountName, trigger);
}

/// <param name="Output">Standard output, trimmed. Shown to the admin, not written to the audit log.</param>
/// <param name="Error">Why the script failed: the error stream, the exit code or a timeout.</param>
public sealed record ScriptRunResult(bool Succeeded, int? ExitCode, string Output, string? Error = null);

/// <summary>Runs custom scripts. The live app starts PowerShell; demo mode only pretends.</summary>
public interface IScriptHost
{
    Task<ScriptRunResult> RunAsync(CustomScript script, ScriptContext context, CancellationToken cancellationToken = default);
}
