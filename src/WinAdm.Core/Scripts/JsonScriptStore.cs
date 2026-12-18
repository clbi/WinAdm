using System.Text.Json;
using WinAdm.Core.Onboarding;

namespace WinAdm.Core.Scripts;

/// <summary>Keeps each script as <c>&lt;id&gt;.json</c> in one folder, like <see cref="JsonTemplateStore"/>.</summary>
public sealed class JsonScriptStore(string directory) : IScriptStore
{
    public string Directory { get; } = directory;

    public async Task<IReadOnlyList<CustomScript>> ListAsync(CancellationToken cancellationToken = default)
    {
        if (!System.IO.Directory.Exists(Directory))
        {
            return [];
        }

        var scripts = new List<CustomScript>();
        foreach (var file in System.IO.Directory.EnumerateFiles(Directory, "*.json"))
        {
            if (await ReadAsync(file, cancellationToken).ConfigureAwait(false) is { } script)
            {
                scripts.Add(script);
            }
        }

        return scripts.OrderBy(s => s.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
    }

    public async Task<CustomScript?> GetAsync(string id, CancellationToken cancellationToken = default)
    {
        var path = PathFor(id);
        return File.Exists(path) ? await ReadAsync(path, cancellationToken).ConfigureAwait(false) : null;
    }

    public async Task SaveAsync(CustomScript script, CancellationToken cancellationToken = default)
    {
        System.IO.Directory.CreateDirectory(Directory);
        var path = PathFor(script.Id);
        var temp = path + ".tmp";
        await using (var stream = File.Create(temp))
        {
            await JsonSerializer.SerializeAsync(stream, script, JsonTemplateStore.JsonOptions, cancellationToken).ConfigureAwait(false);
        }

        File.Move(temp, path, overwrite: true);
    }

    public Task DeleteAsync(string id, CancellationToken cancellationToken = default)
    {
        File.Delete(PathFor(id));
        return Task.CompletedTask;
    }

    private static async Task<CustomScript?> ReadAsync(string file, CancellationToken cancellationToken)
    {
        await using var stream = File.OpenRead(file);
        try
        {
            var script = await JsonSerializer.DeserializeAsync<CustomScript>(stream, JsonTemplateStore.JsonOptions, cancellationToken).ConfigureAwait(false);
            return script is null ? null : script with
            {
                Content = script.Content ?? string.Empty,
                TimeoutSeconds = script.TimeoutSeconds <= 0 ? CustomScript.DefaultTimeoutSeconds : script.TimeoutSeconds,
            };
        }
        catch (JsonException ex)
        {
            throw new InvalidDataException($"The script file {Path.GetFileName(file)} is not valid: {ex.Message}", ex);
        }
    }

    private string PathFor(string id)
    {
        if (string.IsNullOrWhiteSpace(id) || id.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || id.Contains(".."))
        {
            throw new ArgumentException($"\"{id}\" is not a valid script id.", nameof(id));
        }

        return Path.Combine(Directory, id + ".json");
    }
}
