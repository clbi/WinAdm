using WinAdm.Core.Abstractions;
using WinAdm.Core.Scripts;
using WinAdm.Demo;

namespace WinAdm.Core.Tests.Automation;

/// <summary>A clock the test moves by hand, in a fixed time zone.</summary>
internal sealed class ManualClock(DateTimeOffset now, TimeZoneInfo? zone = null) : TimeProvider
{
    public DateTimeOffset Now { get; set; } = now;

    public override DateTimeOffset GetUtcNow() => Now;

    public override TimeZoneInfo LocalTimeZone { get; } = zone ?? TimeZoneInfo.Utc;
}

/// <summary>Records every script it is asked to run and answers with <see cref="Result"/>.</summary>
internal sealed class RecordingScriptHost : IScriptHost
{
    public List<(CustomScript Script, ScriptContext Context)> Runs { get; } = [];

    public Func<CustomScript, ScriptRunResult> Result { get; set; } = s => new ScriptRunResult(true, 0, $"ran {s.Name}");

    public Task<ScriptRunResult> RunAsync(CustomScript script, ScriptContext context, CancellationToken cancellationToken = default)
    {
        Runs.Add((script, context));
        return Task.FromResult(Result(script));
    }
}

/// <summary>A temporary folder per test, removed afterwards.</summary>
public abstract class TempFolderTest : IDisposable
{
    protected static readonly Session Session = new($"admin@{DemoData.Domain}", "Admin", DemoData.TenantName, DemoData.ForestName, ConnectionMode.Demo);

    protected string Dir { get; } = Path.Combine(Path.GetTempPath(), "winadm-automation-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(Dir))
        {
            Directory.Delete(Dir, recursive: true);
        }

        GC.SuppressFinalize(this);
    }
}
