using WinAdm.Core.Scripts;

namespace WinAdm.Demo;

/// <summary>Example scripts for the demo company, written to the script folder the first time demo mode runs.</summary>
public static class DemoScripts
{
    public const string HomeFolderId = "demo-home-folder";
    public const string NotifyHrId = "demo-notify-hr";
    public const string ArchiveHomeFolderId = "demo-archive-home-folder";

    public static IReadOnlyList<CustomScript> All { get; } =
    [
        new(
            HomeFolderId,
            "Create home folder",
            "Creates \\\\files\\home$\\<sam> and gives the user full control.",
            """
            $path = "\\files.corp.fabrikam.example\home$\$($WinAdm.SamAccountName)"
            New-Item -ItemType Directory -Path $path -Force | Out-Null
            icacls $path /grant "FABRIKAM\$($WinAdm.SamAccountName):(OI)(CI)F" | Out-Null
            Write-Output "Created $path"
            """),
        new(
            NotifyHrId,
            "Notify HR system",
            "Tells the HR system that the account changed.",
            """
            $body = @{ upn = $WinAdm.UserPrincipalName; event = $WinAdm.Trigger } | ConvertTo-Json
            Invoke-RestMethod -Method Post -Uri 'https://hr.fabrikam.example/api/accounts' -Body $body -ContentType 'application/json'
            Write-Output "HR notified about $($WinAdm.UserPrincipalName)"
            """,
            TimeoutSeconds: 60),
        new(
            ArchiveHomeFolderId,
            "Archive home folder",
            "Moves the home folder to the archive share.",
            """
            $from = "\\files.corp.fabrikam.example\home$\$($WinAdm.SamAccountName)"
            $to = "\\files.corp.fabrikam.example\archive$\$($WinAdm.SamAccountName)"
            Move-Item -Path $from -Destination $to
            Write-Output "Archived to $to"
            """),
    ];

    public static async Task SeedAsync(IScriptStore store, CancellationToken cancellationToken = default)
    {
        if ((await store.ListAsync(cancellationToken).ConfigureAwait(false)).Count > 0)
        {
            return;
        }

        foreach (var script in All)
        {
            await store.SaveAsync(script, cancellationToken).ConfigureAwait(false);
        }
    }
}

/// <summary>
/// Demo mode never starts PowerShell: a demo script must not touch the admin's real machine or network.
/// It reports what would have run. A script whose text contains <c>throw</c> on its own line fails, so failures can be tried out.
/// </summary>
public sealed class DemoScriptHost(TimeSpan? delay = null) : IScriptHost
{
    private readonly TimeSpan _delay = delay ?? TimeSpan.FromMilliseconds(400);

    public async Task<ScriptRunResult> RunAsync(CustomScript script, ScriptContext context, CancellationToken cancellationToken = default)
    {
        if (_delay > TimeSpan.Zero)
        {
            await Task.Delay(_delay, cancellationToken).ConfigureAwait(false);
        }

        var throws = script.Content.Split('\n').Select(l => l.Trim()).FirstOrDefault(l => l.StartsWith("throw", StringComparison.OrdinalIgnoreCase));
        if (throws is not null)
        {
            return new ScriptRunResult(false, 1, string.Empty, $"Demo: the script stopped at \"{throws}\".");
        }

        return new ScriptRunResult(true, 0, $"Demo: \"{script.Name}\" would run for {context.UserPrincipalName} ({context.Trigger}). Nothing was run.");
    }
}
