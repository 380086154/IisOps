using IisOps.Core;

namespace IisOps.Infrastructure;

internal sealed class MemoryDeployPaths : IDeployPathStore
{
    private readonly Dictionary<string, DeployPathEntry> _entries = new(StringComparer.OrdinalIgnoreCase);

    public string? Get(string siteName, string? sitePath, bool frontend)
    {
        var key = DeployPathKey.Create(siteName, sitePath);
        if (!_entries.TryGetValue(key, out var entry))
        {
            entry = _entries.Values.FirstOrDefault(item => item.SiteName.EqualsIgnoreCase(siteName) && item.SitePath.Length == 0);
        }

        var path = entry is null ? null : frontend ? entry.Frontend : entry.Backend;
        return string.IsNullOrWhiteSpace(path) ? null : path;
    }

    public void Set(string siteName, string? sitePath, bool frontend, string path)
    {
        var key = DeployPathKey.Create(siteName, sitePath);
        _entries.TryGetValue(key, out var entry);
        var frontendPath = frontend ? path : entry?.Frontend;
        var backendPath = frontend ? entry?.Backend : path;
        _entries[key] = new DeployPathEntry(siteName, DeployPathKey.Normalize(sitePath), key, frontendPath, backendPath);
    }

    public IReadOnlyList<DeployPathEntry> All() => _entries.Values.ToArray();
}
