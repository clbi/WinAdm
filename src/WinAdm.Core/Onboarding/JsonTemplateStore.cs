using System.Text.Json;
using System.Text.Json.Serialization;

namespace WinAdm.Core.Onboarding;

/// <summary>
/// Keeps each template as an indented JSON file (<c>&lt;id&gt;.json</c>) in one folder, so admins can back them up,
/// copy them between machines or keep them in source control.
/// </summary>
public sealed class JsonTemplateStore(string directory) : ITemplateStore
{
    public static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Converters = { new JsonStringEnumConverter() },
    };

    public string Directory { get; } = directory;

    /// <summary>The default folder for one tenant: %LOCALAPPDATA%\WinAdm\Templates\&lt;tenant&gt;.</summary>
    public static string DefaultDirectory(string tenantKey)
    {
        var safe = string.Concat(tenantKey.Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c));
        return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "WinAdm", "Templates", safe);
    }

    public async Task<IReadOnlyList<OnboardingTemplate>> ListAsync(CancellationToken cancellationToken = default)
    {
        if (!System.IO.Directory.Exists(Directory))
        {
            return [];
        }

        var templates = new List<OnboardingTemplate>();
        foreach (var file in System.IO.Directory.EnumerateFiles(Directory, "*.json"))
        {
            await using var stream = File.OpenRead(file);
            try
            {
                if (await JsonSerializer.DeserializeAsync<OnboardingTemplate>(stream, JsonOptions, cancellationToken).ConfigureAwait(false) is { } template)
                {
                    templates.Add(Normalize(template));
                }
            }
            catch (JsonException ex)
            {
                throw new InvalidDataException($"The template file {Path.GetFileName(file)} is not valid: {ex.Message}", ex);
            }
        }

        return templates.OrderBy(t => t.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
    }

    public async Task SaveAsync(OnboardingTemplate template, CancellationToken cancellationToken = default)
    {
        System.IO.Directory.CreateDirectory(Directory);
        var path = PathFor(template.Id);

        // Write to a temporary file first so a crash never leaves half a template behind.
        var temp = path + ".tmp";
        await using (var stream = File.Create(temp))
        {
            await JsonSerializer.SerializeAsync(stream, template, JsonOptions, cancellationToken).ConfigureAwait(false);
        }

        File.Move(temp, path, overwrite: true);
    }

    public Task DeleteAsync(string templateId, CancellationToken cancellationToken = default)
    {
        File.Delete(PathFor(templateId));
        return Task.CompletedTask;
    }

    private string PathFor(string id)
    {
        if (string.IsNullOrWhiteSpace(id) || id.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || id.Contains(".."))
        {
            throw new ArgumentException($"\"{id}\" is not a valid template id.", nameof(id));
        }

        return Path.Combine(Directory, id + ".json");
    }

    // Files edited by hand may leave lists out; treat that as empty rather than failing later.
    internal static OnboardingTemplate Normalize(OnboardingTemplate t) => t with
    {
        Naming = t.Naming ?? NamingRules.Default,
        Groups = t.Groups ?? [],
        Licenses = t.Licenses ?? [],
        Mailbox = t.Mailbox is null ? TemplateMailbox.Default : t.Mailbox with { AliasFormats = t.Mailbox.AliasFormats ?? [] },
        // No scripts is stored as no property, so templates without scripts read and compare the same as before scripts existed.
        Scripts = t.Scripts is { Count: > 0 } ? t.Scripts : null,
    };
}
