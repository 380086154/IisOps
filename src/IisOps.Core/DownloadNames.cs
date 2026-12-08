namespace IisOps.Core;

public static class DownloadNames
{
    public static bool IsArchiveName(string? name)
    {
        if (DeployFiles.IsArchive(name))
        {
            return true;
        }

        var file = Path.GetFileName(name ?? "");
        return file.EndsWith(".zip.001", StringComparison.OrdinalIgnoreCase)
            || file.Contains(".zip.", StringComparison.OrdinalIgnoreCase)
            || file.Contains(".7z.", StringComparison.OrdinalIgnoreCase)
            || file.Contains(".rar.", StringComparison.OrdinalIgnoreCase);
    }

    public static string Bundle(string site, string target, DateTimeOffset created)
    {
        var stamp = created.ToUniversalTime().ToString("yyyyMMdd-HHmmss", System.Globalization.CultureInfo.InvariantCulture);
        return $"{Safe(site)}-{Safe(target)}-{stamp}.zip";
    }

    public static string Single(string site, string fileName) =>
        $"{Safe(site)}-{Safe(Path.GetFileName(fileName))}.zip";

    public static string Safe(string? text)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var chars = (text ?? "").Select(ch => invalid.Contains(ch) || ch is ' ' ? '_' : ch).ToArray();
        var name = new string(chars).Trim('_');
        return name.Length == 0 ? "file" : name;
    }
}
