using System.Globalization;
using System.Text;

namespace IisOps.Core;

public sealed record DeployPathEntry(long Id, string Name, string? Path, bool Restart, int Sort, string? VersionRule = null);

/// <summary>同一个 SiteId 下的部署项目录。Site 取该组里 Id 最大的一条记录上的站点名。</summary>
public sealed record DeployPathGroupData(long SiteId, string Site, IReadOnlyList<DeployPathEntry> Paths);

public static class DeployPathGroups
{
    public static IReadOnlyList<DeployPathGroupData> Group(IReadOnlyList<DeployItem> items)
    {
        return items
            .GroupBy(item => item.SiteId)
            .Select(group =>
            {
                var paths = group
                    .OrderBy(item => item.Sort)
                    .ThenBy(item => item.Id)
                    .Select(item => new DeployPathEntry(item.Id, item.Name, item.Path, item.Restart, item.Sort, item.VersionRule))
                    .ToArray();
                var site = group.OrderBy(item => item.Id).Last().SiteName;
                return new DeployPathGroupData(group.Key, site, paths);
            })
            .OrderBy(group => group.SiteId)
            .ToArray();
    }

    public static string Fingerprint(DeployPathGroupData group)
    {
        var builder = new StringBuilder();
        builder.Append(group.SiteId.ToString(CultureInfo.InvariantCulture)).Append('\u001f').Append(group.Site).Append('\n');
        foreach (var path in group.Paths.OrderBy(item => item.Id))
        {
            builder.Append(path.Id.ToString(CultureInfo.InvariantCulture)).Append('\u001f')
                .Append(path.Name).Append('\u001f')
                .Append(path.Path).Append('\u001f')
                .Append(path.Restart).Append('\u001f')
                .Append(path.Sort.ToString(CultureInfo.InvariantCulture)).Append('\u001f')
                .Append(path.VersionRule).Append('\n');
        }

        return builder.ToString();
    }
}
