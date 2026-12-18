using System.Diagnostics;
using System.Text;

namespace WinAdm.Core.Scripts;

/// <summary>
/// Runs a custom script in a new PowerShell process on the admin's machine, as the signed-in Windows user.
/// PowerShell 7 (<c>pwsh</c>) is used when installed, otherwise Windows PowerShell 5.1.
/// </summary>
/// <remarks>
/// The user's details reach the script as environment variables that a short preamble copies into <c>$WinAdm</c>,
/// so a name with quotes or <c>$(...)</c> in it is only ever data. The script is written to a temporary file and
/// started with <c>-File</c>, so <c>exit 1</c> and unhandled errors fail the step.
/// </remarks>
public sealed class PowerShellScriptHost(string? executable = null) : IScriptHost
{
    public const string VariablePrefix = "WINADM_";

    public string Executable { get; } = executable ?? FindPowerShell();

    public async Task<ScriptRunResult> RunAsync(CustomScript script, ScriptContext context, CancellationToken cancellationToken = default)
    {
        var path = Path.Combine(Path.GetTempPath(), $"winadm-{Guid.NewGuid():N}.ps1");

        // A BOM makes Windows PowerShell 5.1 read the file as UTF-8 instead of the ANSI code page.
        await File.WriteAllTextAsync(path, BuildScript(script, context), new UTF8Encoding(encoderShouldEmitUTF8Identifier: true), cancellationToken).ConfigureAwait(false);
        try
        {
            var start = new ProcessStartInfo(Executable)
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8,
            };
            foreach (var arg in Arguments(path))
            {
                start.ArgumentList.Add(arg);
            }

            foreach (var (name, value) in EnvironmentFor(context))
            {
                start.Environment[name] = value;
            }

            using var process = new Process { StartInfo = start };
            try
            {
                process.Start();
            }
            catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
            {
                return new ScriptRunResult(false, null, string.Empty, $"Could not start PowerShell ({Executable}): {ex.Message}");
            }

            var stdout = process.StandardOutput.ReadToEndAsync(CancellationToken.None);
            var stderr = process.StandardError.ReadToEndAsync(CancellationToken.None);

            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(script.TimeoutSeconds));
            try
            {
                await process.WaitForExitAsync(timeout.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                process.Kill(entireProcessTree: true);
                cancellationToken.ThrowIfCancellationRequested();
                return new ScriptRunResult(false, null, (await stdout.ConfigureAwait(false)).Trim(), $"Stopped after {script.TimeoutSeconds} seconds.");
            }

            var output = (await stdout.ConfigureAwait(false)).Trim();
            var errors = (await stderr.ConfigureAwait(false)).Trim();
            return process.ExitCode == 0
                ? new ScriptRunResult(true, 0, errors.Length == 0 ? output : $"{output}\n{errors}".Trim())
                : new ScriptRunResult(false, process.ExitCode, output, errors.Length > 0 ? FirstLines(errors) : $"Exit code {process.ExitCode}.");
        }
        finally
        {
            try
            {
                File.Delete(path);
            }
            catch (IOException)
            {
            }
        }
    }

    public static IReadOnlyList<string> Arguments(string scriptPath) =>
        ["-NoLogo", "-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-File", scriptPath];

    public static IReadOnlyDictionary<string, string> EnvironmentFor(ScriptContext context) =>
        context.Variables.ToDictionary(v => VariablePrefix + v.Key.ToUpperInvariant(), v => v.Value);

    /// <summary>The file that is run: a preamble that builds <c>$WinAdm</c> from the environment, then the admin's script.</summary>
    public static string BuildScript(CustomScript script, ScriptContext context)
    {
        var builder = new StringBuilder();
        builder.AppendLine("$ErrorActionPreference = 'Stop'");
        builder.AppendLine("$WinAdm = [pscustomobject]@{");
        foreach (var name in context.Variables.Keys)
        {
            builder.AppendLine($"    {name} = $env:{VariablePrefix}{name.ToUpperInvariant()}");
        }

        builder.AppendLine("}");
        builder.AppendLine(script.Content);
        return builder.ToString();
    }

    private static string FirstLines(string text)
    {
        var lines = text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        return string.Join(" ", lines.Take(3));
    }

    private static string FindPowerShell()
    {
        var names = OperatingSystem.IsWindows() ? new[] { "pwsh.exe", "powershell.exe" } : ["pwsh"];
        var dirs = (Environment.GetEnvironmentVariable("PATH") ?? string.Empty).Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries);
        foreach (var name in names)
        {
            foreach (var dir in dirs)
            {
                var candidate = Path.Combine(dir, name);
                if (File.Exists(candidate))
                {
                    return candidate;
                }
            }
        }

        return names[^1];
    }
}
