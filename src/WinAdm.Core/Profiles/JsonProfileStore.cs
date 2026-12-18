using System.Text.Json;
using WinAdm.Core.Onboarding;

namespace WinAdm.Core.Profiles;

/// <summary>Keeps the customer list as one indented JSON file. Nothing leaves the PC.</summary>
public sealed class JsonProfileStore(string path) : IProfileStore
{
    public string Path { get; } = path;

    public async Task<ProfileList> LoadAsync(CancellationToken cancellationToken = default)
    {
        if (!File.Exists(Path))
        {
            return ProfileList.Empty;
        }

        await using var stream = File.OpenRead(Path);
        try
        {
            var file = await JsonSerializer.DeserializeAsync<ProfileFile>(stream, JsonTemplateStore.JsonOptions, cancellationToken).ConfigureAwait(false);
            return file is null ? ProfileList.Empty : new ProfileList(file.Profiles ?? [], file.LastUsedId);
        }
        catch (JsonException ex)
        {
            throw new InvalidDataException($"{System.IO.Path.GetFileName(Path)} is not valid: {ex.Message}", ex);
        }
    }

    public async Task SaveAsync(ProfileList profiles, CancellationToken cancellationToken = default)
    {
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(Path))!);

        // Write to a temporary file first so a crash never leaves a half-written customer list behind.
        var temp = Path + ".tmp";
        await using (var stream = File.Create(temp))
        {
            await JsonSerializer.SerializeAsync(stream, new ProfileFile([.. profiles.Profiles], profiles.LastUsedId), JsonTemplateStore.JsonOptions, cancellationToken).ConfigureAwait(false);
        }

        File.Move(temp, Path, overwrite: true);
    }

    private sealed record ProfileFile(List<ConnectionProfile>? Profiles, string? LastUsedId);
}
