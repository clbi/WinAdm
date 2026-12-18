using System.Text.Json;
using System.Text.Json.Nodes;

namespace WinAdm.Core.Onboarding;

/// <summary>What importing one template would do.</summary>
public enum TemplateImportAction
{
    /// <summary>No template with this id exists yet.</summary>
    Add,

    /// <summary>A template with this id exists and differs; it is replaced.</summary>
    Replace,

    /// <summary>The same template is already saved; nothing changes.</summary>
    Unchanged,

    /// <summary>The template has errors and is skipped.</summary>
    Skip,
}

/// <summary>One template from an import file, with what importing it would do and anything to fix first.</summary>
public sealed record TemplateImportItem(
    OnboardingTemplate Template,
    TemplateImportAction Action,
    string? ReplacesName,
    IReadOnlyList<string> Errors,
    IReadOnlyList<string> Warnings);

/// <summary>Everything an import file would change. Nothing is saved until <see cref="TemplateExchange.ApplyAsync"/> runs.</summary>
public sealed record TemplateImportPreview(IReadOnlyList<TemplateImportItem> Items, IReadOnlyList<string> FileErrors)
{
    public int ChangeCount => Items.Count(i => i.Action is TemplateImportAction.Add or TemplateImportAction.Replace);

    public string Summary
    {
        get
        {
            if (FileErrors.Count > 0)
            {
                return string.Join(" ", FileErrors);
            }

            var parts = new[]
            {
                (TemplateImportAction.Add, "new"),
                (TemplateImportAction.Replace, "updated"),
                (TemplateImportAction.Unchanged, "unchanged"),
                (TemplateImportAction.Skip, "skipped because of errors"),
            }
            .Select(p => (Count: Items.Count(i => i.Action == p.Item1), Label: p.Item2))
            .Where(p => p.Count > 0)
            .Select(p => $"{p.Count} {p.Label}");
            return Items.Count == 0 ? "The file has no templates." : string.Join(", ", parts) + ".";
        }
    }
}

/// <summary>
/// Templates as code: export templates to one JSON file that can be reviewed, kept in source control and imported
/// on another machine or in another tenant. Import shows what would change before anything is saved.
/// </summary>
/// <remarks>
/// The file is <c>{ "format": "winadm-templates", "version": 1, "templates": [ … ] }</c>. A single template object,
/// as stored in the template folder, can be imported too.
/// </remarks>
public static class TemplateExchange
{
    public const string Format = "winadm-templates";
    public const int CurrentVersion = 1;

    /// <summary>The export file for these templates, sorted by name so diffs stay small.</summary>
    public static string Export(IEnumerable<OnboardingTemplate> templates, DateTimeOffset? exportedAt = null)
    {
        var root = new JsonObject
        {
            ["format"] = Format,
            ["version"] = CurrentVersion,
        };
        if (exportedAt is { } at)
        {
            root["exportedAt"] = at.ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ssZ", System.Globalization.CultureInfo.InvariantCulture);
        }

        var list = new JsonArray();
        foreach (var template in templates.OrderBy(t => t.Name, StringComparer.OrdinalIgnoreCase).ThenBy(t => t.Id, StringComparer.Ordinal))
        {
            list.Add(JsonSerializer.SerializeToNode(template, JsonTemplateStore.JsonOptions));
        }

        root["templates"] = list;
        return root.ToJsonString(JsonTemplateStore.JsonOptions) + Environment.NewLine;
    }

    /// <summary>Reads an export file (or one template file) and compares it with the saved templates.</summary>
    /// <param name="knownGroupIds">Group ids in the signed-in tenant. Null skips the check.</param>
    /// <param name="knownSkuIds">License SKU ids the tenant owns. Null skips the check.</param>
    public static TemplateImportPreview Preview(
        string json,
        IReadOnlyList<OnboardingTemplate> existing,
        IReadOnlySet<string>? knownGroupIds = null,
        IReadOnlySet<string>? knownSkuIds = null)
    {
        IReadOnlyList<OnboardingTemplate> templates;
        try
        {
            templates = Parse(json);
        }
        catch (Exception ex) when (ex is JsonException or InvalidDataException)
        {
            return new TemplateImportPreview([], [ex is JsonException ? $"The file is not valid JSON: {ex.Message}" : ex.Message]);
        }

        var byId = existing.ToDictionary(t => t.Id, StringComparer.Ordinal);
        var items = new List<TemplateImportItem>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var template in templates)
        {
            var errors = new List<string>(template.Validate());
            var warnings = new List<string>();
            if (string.IsNullOrWhiteSpace(template.Id) || template.Id.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || template.Id.Contains(".."))
            {
                errors.Add($"\"{template.Id}\" is not a valid template id.");
            }
            else if (!seen.Add(template.Id))
            {
                errors.Add($"The id \"{template.Id}\" is used by more than one template in the file.");
            }

            if (knownGroupIds is not null)
            {
                warnings.AddRange(template.Groups.Where(g => !knownGroupIds.Contains(g.Id))
                    .Select(g => $"The group {g.DisplayName} ({g.Id}) does not exist in this tenant."));
            }

            if (knownSkuIds is not null)
            {
                warnings.AddRange(template.Licenses.Where(l => !knownSkuIds.Contains(l.SkuId))
                    .Select(l => $"The tenant has no {l.Name} licenses ({l.SkuId})."));
            }

            byId.TryGetValue(template.Id, out var current);
            var action = errors.Count > 0 ? TemplateImportAction.Skip
                : current is null ? TemplateImportAction.Add
                : SameContent(current, template) ? TemplateImportAction.Unchanged
                : TemplateImportAction.Replace;
            items.Add(new TemplateImportItem(template, action, current?.Name, errors, warnings));
        }

        return new TemplateImportPreview(items, []);
    }

    /// <summary>Saves every new or changed template in the preview. Returns how many were saved.</summary>
    public static async Task<int> ApplyAsync(TemplateImportPreview preview, ITemplateStore store, CancellationToken cancellationToken = default)
    {
        var saved = 0;
        foreach (var item in preview.Items.Where(i => i.Action is TemplateImportAction.Add or TemplateImportAction.Replace))
        {
            await store.SaveAsync(item.Template, cancellationToken).ConfigureAwait(false);
            saved++;
        }

        return saved;
    }

    private static List<OnboardingTemplate> Parse(string json)
    {
        var node = JsonNode.Parse(json, documentOptions: new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true })
            ?? throw new InvalidDataException("The file is empty.");
        if (node is not JsonObject root)
        {
            throw new InvalidDataException("The file must hold a JSON object.");
        }

        if (root["templates"] is null)
        {
            // One template on its own, like the files in the template folder.
            return [Single(root)];
        }

        if (root["format"]?.GetValue<string>() is { } format && format != Format)
        {
            throw new InvalidDataException($"The file is a \"{format}\" file, not WinAdm templates.");
        }

        var version = root["version"]?.GetValue<int>() ?? CurrentVersion;
        if (version > CurrentVersion)
        {
            throw new InvalidDataException($"The file was made by a newer WinAdm (format version {version}). Update WinAdm to import it.");
        }

        if (root["templates"] is not JsonArray array)
        {
            throw new InvalidDataException("\"templates\" must be a list.");
        }

        return array.Select((item, index) => item is JsonObject obj
            ? Single(obj)
            : throw new InvalidDataException($"Template {index + 1} is not a JSON object.")).ToList();
    }

    private static OnboardingTemplate Single(JsonObject obj)
    {
        var template = obj.Deserialize<OnboardingTemplate>(JsonTemplateStore.JsonOptions)
            ?? throw new InvalidDataException("A template is empty.");
        return JsonTemplateStore.Normalize(template);
    }

    private static bool SameContent(OnboardingTemplate a, OnboardingTemplate b) =>
        JsonSerializer.Serialize(a, JsonTemplateStore.JsonOptions) == JsonSerializer.Serialize(b, JsonTemplateStore.JsonOptions);
}
