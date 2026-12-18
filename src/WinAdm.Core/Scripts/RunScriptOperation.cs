using WinAdm.Core.Abstractions;

namespace WinAdm.Core.Scripts;

/// <summary>
/// Runs one custom script for one user. Like every write it goes through <see cref="OperationRunner"/>, so the
/// change log records that the script ran, for whom and whether it worked. The script's output is kept on
/// <see cref="LastRun"/> for the admin to read; it is not logged, since scripts may print anything.
/// </summary>
public sealed class RunScriptOperation(IScriptHost host, CustomScript script, ScriptContext context) : IOperation
{
    public CustomScript Script { get; } = script;

    public ScriptContext Context { get; } = context;

    /// <summary>The result of the last run, or null before it has run.</summary>
    public ScriptRunResult? LastRun { get; private set; }

    public string Name => $"Run script: {Script.Name}";

    public PlannedChange Change => new(Context.UserPrincipalName, "Custom script", null, Script.Name);

    public Task<IReadOnlyList<PlannedChange>> PreviewAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<PlannedChange>>([Change]);

    public async Task<OperationResult> ExecuteAsync(CancellationToken cancellationToken = default)
    {
        LastRun = await host.RunAsync(Script, Context, cancellationToken).ConfigureAwait(false);
        return LastRun.Succeeded
            ? OperationResult.Success([Change])
            : OperationResult.Failure($"{Script.Name}: {LastRun.Error ?? "the script failed"}");
    }

    /// <summary>Runs the script and throws when it fails. Used where a step reports failure by throwing.</summary>
    public async Task RunOrThrowAsync(CancellationToken cancellationToken)
    {
        var result = await ExecuteAsync(cancellationToken).ConfigureAwait(false);
        if (!result.Succeeded)
        {
            throw new ScriptFailedException(LastRun?.Error ?? result.Error ?? "The script failed.");
        }
    }
}

public sealed class ScriptFailedException(string message) : Exception(message);
