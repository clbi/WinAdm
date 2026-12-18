using System.Text.Json;
using WinAdm.Core.Onboarding;

namespace WinAdm.Core.Scheduling;

/// <summary>
/// Keeps every scheduled action for one tenant in a single JSON file. Writes go to a temporary file first,
/// so a crash never leaves a half-written schedule. Finished actions are kept as history.
/// </summary>
public sealed class JsonScheduleStore(string path) : IScheduleStore
{
    private readonly SemaphoreSlim _lock = new(1, 1);

    public string Path { get; } = path;

    public async Task<IReadOnlyList<ScheduledAction>> ListAsync(CancellationToken cancellationToken = default)
    {
        await _lock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            return Sort(await ReadAsync(cancellationToken).ConfigureAwait(false));
        }
        finally
        {
            _lock.Release();
        }
    }

    public async Task SaveAsync(ScheduledAction action, CancellationToken cancellationToken = default)
    {
        await _lock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var all = await ReadAsync(cancellationToken).ConfigureAwait(false);
            var index = all.FindIndex(a => a.Id == action.Id);
            if (index >= 0)
            {
                all[index] = action;
            }
            else
            {
                all.Add(action);
            }

            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(Path))!);
            var temp = Path + ".tmp";
            await using (var stream = File.Create(temp))
            {
                await JsonSerializer.SerializeAsync(stream, Sort(all), JsonTemplateStore.JsonOptions, cancellationToken).ConfigureAwait(false);
            }

            File.Move(temp, Path, overwrite: true);
        }
        finally
        {
            _lock.Release();
        }
    }

    private async Task<List<ScheduledAction>> ReadAsync(CancellationToken cancellationToken)
    {
        if (!File.Exists(Path))
        {
            return [];
        }

        await using var stream = File.OpenRead(Path);
        try
        {
            return await JsonSerializer.DeserializeAsync<List<ScheduledAction>>(stream, JsonTemplateStore.JsonOptions, cancellationToken).ConfigureAwait(false) ?? [];
        }
        catch (JsonException ex)
        {
            throw new InvalidDataException($"The schedule file {Path} is not valid: {ex.Message}", ex);
        }
    }

    private static List<ScheduledAction> Sort(IEnumerable<ScheduledAction> actions) =>
        actions.OrderBy(a => a.DueAt).ThenBy(a => a.CreatedAt).ToList();
}
