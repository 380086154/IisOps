using System.Text.Json;

namespace IisOps.Core;

public sealed record WindowSize(double Width, double Height, bool Maximized)
{
    public const double MinimumWidth = 640;

    public const double MinimumHeight = 360;

    public const double MaximumEdge = 16000;
}

public static class WindowSizeStore
{
    public static string DefaultPath => AppPaths.WindowFile;

    public static WindowSize? TryRead(string path) => File.Exists(path) ? Read(path) : null;

    private static WindowSize? Read(string path)
    {
        try
        {
            if (!File.Exists(path))
            {
                return null;
            }

            var stored = JsonSerializer.Deserialize<Stored>(File.ReadAllText(path));
            if (stored is null)
            {
                return null;
            }

            if (stored.Width is < WindowSize.MinimumWidth or > WindowSize.MaximumEdge
                || stored.Height is < WindowSize.MinimumHeight or > WindowSize.MaximumEdge)
            {
                return null;
            }

            return new WindowSize(stored.Width, stored.Height, stored.Maximized);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return null;
        }
    }

    public static void TryWrite(string path, WindowSize size)
    {
        try
        {
            var directory = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }

            var json = JsonSerializer.Serialize(new Stored(size.Width, size.Height, size.Maximized));
            File.WriteAllText(path, json);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }

    private sealed record Stored(double Width, double Height, bool Maximized);
}
