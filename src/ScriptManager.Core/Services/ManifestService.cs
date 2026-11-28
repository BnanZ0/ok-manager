using System.Text.Json;
using System.Text.Json.Serialization;
using ScriptManager.Core.Models;

namespace ScriptManager.Core.Services;

public sealed record ManifestLoadResult(
    IReadOnlyList<ScriptManifest> Manifests,
    IReadOnlyList<string> Errors);

public sealed class ManifestService
{
    public static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        WriteIndented = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) }
    };

    private readonly AppPaths _paths;

    public ManifestService(AppPaths paths)
    {
        _paths = paths;
    }

    public ManifestLoadResult LoadAll()
    {
        _paths.EnsureDirectoriesExist();

        var manifests = new List<ScriptManifest>();
        var errors = new List<string>();
        var seenIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        if (!Directory.Exists(_paths.ScriptsDirectory))
        {
            return new ManifestLoadResult(manifests, errors);
        }

        foreach (var file in Directory.EnumerateFiles(_paths.ScriptsDirectory, "*.json", SearchOption.TopDirectoryOnly)
                     .OrderBy(f => f, StringComparer.OrdinalIgnoreCase))
        {
            try
            {
                var json = File.ReadAllText(file);
                var manifest = JsonSerializer.Deserialize<ScriptManifest>(json, JsonOptions);
                if (manifest is null)
                {
                    errors.Add($"{Path.GetFileName(file)}: JSON deserialized to null.");
                    continue;
                }

                var validationError = Validate(manifest);
                if (validationError is not null)
                {
                    errors.Add($"{Path.GetFileName(file)}: {validationError}");
                    continue;
                }

                if (!seenIds.Add(manifest.Id))
                {
                    errors.Add($"{Path.GetFileName(file)}: Duplicate manifest id '{manifest.Id}'.");
                    continue;
                }

                if (!manifest.SupportsChildSession && manifest.DefaultSessionMode == ExecutionSessionMode.ChildSession)
                {
                    manifest.DefaultSessionMode = ExecutionSessionMode.MainDesktop;
                }

                manifest.ManifestPath = file;
                manifests.Add(manifest);
            }
            catch (Exception ex)
            {
                errors.Add($"{Path.GetFileName(file)}: {ex.Message}");
            }
        }

        return new ManifestLoadResult(manifests, errors);
    }

    public async Task SaveAsync(ScriptManifest manifest, CancellationToken cancellationToken = default)
    {
        var validationError = Validate(manifest);
        if (validationError is not null)
        {
            throw new InvalidOperationException(validationError);
        }

        _paths.EnsureDirectoriesExist();
        var path = manifest.ManifestPath ?? Path.Combine(_paths.ScriptsDirectory, $"{manifest.Id}.json");
        var json = JsonSerializer.Serialize(manifest, JsonOptions);
        await File.WriteAllTextAsync(path, json, cancellationToken).ConfigureAwait(false);
        manifest.ManifestPath = path;
    }

    public static string? Validate(ScriptManifest manifest)
    {
        if (string.IsNullOrWhiteSpace(manifest.Id))
            return "Missing required field 'id'.";
        if (string.IsNullOrWhiteSpace(manifest.Name))
            return "Missing required field 'name'.";
        if (string.IsNullOrWhiteSpace(manifest.Executable))
            return "Missing required field 'executable'.";
        if (manifest.Source is null)
            return "Missing required field 'source'.";

        if (manifest.Source.Type == DownloadSourceType.GitHubRelease &&
            string.IsNullOrWhiteSpace(manifest.Source.Repo))
        {
            return "GitHubRelease source requires 'source.repo' (owner/repo).";
        }

        if (manifest.Source.Type == DownloadSourceType.DirectUrl &&
            string.IsNullOrWhiteSpace(manifest.Source.DirectUrl))
        {
            return "DirectUrl source requires 'source.directUrl'.";
        }

        return null;
    }
}
