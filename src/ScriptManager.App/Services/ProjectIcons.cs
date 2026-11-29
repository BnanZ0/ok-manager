using System.Collections.Concurrent;
using Avalonia.Media.Imaging;

namespace ScriptManager.App.Services;

/// <summary>Loads and caches project icons (scripts/icons/*), so cards and the add dialog share one bitmap.</summary>
public static class ProjectIcons
{
    private static readonly ConcurrentDictionary<string, Bitmap?> Cache = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The icon at <paramref name="path"/>, or null when there is none or it cannot be decoded.</summary>
    public static Bitmap? Load(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return null;
        return Cache.GetOrAdd(path, p =>
        {
            try
            {
                // Decode at display size: cards show the icon at about 28 px, the dialog at 40 px.
                using var stream = File.OpenRead(p);
                return Bitmap.DecodeToWidth(stream, 96, BitmapInterpolationMode.HighQuality);
            }
            catch
            {
                return null;
            }
        });
    }
}
