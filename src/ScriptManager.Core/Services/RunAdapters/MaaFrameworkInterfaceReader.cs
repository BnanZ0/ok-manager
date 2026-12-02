using System.Text;
using System.Text.Json;

namespace ScriptManager.Core.Services.RunAdapters;

public sealed record MaaFrameworkControllerSpec(string Name, string Type);

public sealed record MaaFrameworkTaskSpec(string Name, string Entry);

public sealed record MaaFrameworkInterfaceInfo(
    string InterfacePath,
    string? Name,
    string? Version,
    IReadOnlyList<MaaFrameworkControllerSpec> Controllers,
    IReadOnlyList<string> Resources,
    IReadOnlyList<MaaFrameworkTaskSpec> Tasks)
{
    public bool SupportsAdb => Controllers.Any(c => string.Equals(c.Type, "Adb", StringComparison.OrdinalIgnoreCase));
    public bool SupportsWin32 => Controllers.Any(c => string.Equals(c.Type, "Win32", StringComparison.OrdinalIgnoreCase));

    public string? FindControllerName(string type)
        => Controllers.FirstOrDefault(c => string.Equals(c.Type, type, StringComparison.OrdinalIgnoreCase))?.Name;
}

/// <summary>
/// Reads a MaaFramework project's <c>interface.json</c> (in root or <c>assets/</c>) to discover
/// its supported controller types (Adb / Win32), resources, and tasks.
/// </summary>
public static class MaaFrameworkInterfaceReader
{
    public static MaaFrameworkInterfaceInfo? TryRead(string installDirectory)
    {
        if (string.IsNullOrWhiteSpace(installDirectory) || !Directory.Exists(installDirectory))
            return null;

        var candidates = new[]
        {
            Path.Combine(installDirectory, "interface.json"),
            Path.Combine(installDirectory, "assets", "interface.json")
        };

        var path = candidates.FirstOrDefault(File.Exists);
        if (path is null)
            return null;

        try
        {
            var raw = File.ReadAllText(path, Encoding.UTF8);
            using var doc = JsonDocument.Parse(raw, new JsonDocumentOptions
            {
                CommentHandling = JsonCommentHandling.Skip,
                AllowTrailingCommas = true
            });

            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
                return null;

            var name = TryGetString(root, "name");
            var version = TryGetString(root, "version");

            var controllers = new List<MaaFrameworkControllerSpec>();
            if (root.TryGetProperty("controller", out var ctrlArray) && ctrlArray.ValueKind == JsonValueKind.Array)
            {
                foreach (var item in ctrlArray.EnumerateArray())
                {
                    if (item.ValueKind != JsonValueKind.Object) continue;
                    var cName = TryGetString(item, "name");
                    var cType = TryGetString(item, "type");
                    if (!string.IsNullOrWhiteSpace(cName) && !string.IsNullOrWhiteSpace(cType))
                    {
                        controllers.Add(new MaaFrameworkControllerSpec(cName, cType));
                    }
                }
            }

            var resources = new List<string>();
            if (root.TryGetProperty("resource", out var resArray) && resArray.ValueKind == JsonValueKind.Array)
            {
                foreach (var item in resArray.EnumerateArray())
                {
                    if (item.ValueKind != JsonValueKind.Object) continue;
                    var rName = TryGetString(item, "name");
                    if (!string.IsNullOrWhiteSpace(rName))
                        resources.Add(rName);
                }
            }

            var tasks = new List<MaaFrameworkTaskSpec>();
            if (root.TryGetProperty("task", out var taskArray) && taskArray.ValueKind == JsonValueKind.Array)
            {
                foreach (var item in taskArray.EnumerateArray())
                {
                    if (item.ValueKind != JsonValueKind.Object) continue;
                    var tName = TryGetString(item, "name");
                    var tEntry = TryGetString(item, "entry") ?? tName;
                    if (!string.IsNullOrWhiteSpace(tName) && !string.IsNullOrWhiteSpace(tEntry))
                    {
                        tasks.Add(new MaaFrameworkTaskSpec(tName, tEntry));
                    }
                }
            }

            return new MaaFrameworkInterfaceInfo(path, name, version, controllers, resources, tasks);
        }
        catch
        {
            return null;
        }
    }

    private static string? TryGetString(JsonElement obj, string property)
        => obj.TryGetProperty(property, out var prop) && prop.ValueKind == JsonValueKind.String
            ? prop.GetString()
            : null;
}
