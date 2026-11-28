using System.Text.Json;
using ScriptManager.Core.Models;

namespace ScriptManager.Core.Services;

public sealed class StateStoreService
{
    private readonly AppPaths _paths;
    private readonly SemaphoreSlim _gate = new(1, 1);

    public StateStoreService(AppPaths paths)
    {
        _paths = paths;
    }

    public AppState Load()
    {
        try
        {
            if (!File.Exists(_paths.StateFilePath))
            {
                return new AppState();
            }

            var json = File.ReadAllText(_paths.StateFilePath);
            var state = JsonSerializer.Deserialize<AppState>(json, ManifestService.JsonOptions);
            return state ?? new AppState();
        }
        catch
        {
            return new AppState();
        }
    }

    public async Task SaveAsync(AppState state, CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            _paths.EnsureDirectoriesExist();
            var tempPath = _paths.StateFilePath + ".tmp";
            var json = JsonSerializer.Serialize(state, ManifestService.JsonOptions);
            await File.WriteAllTextAsync(tempPath, json, cancellationToken).ConfigureAwait(false);
            File.Move(tempPath, _paths.StateFilePath, overwrite: true);
        }
        finally
        {
            _gate.Release();
        }
    }
}
