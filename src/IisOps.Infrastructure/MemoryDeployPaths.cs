using IisOps.Core;

namespace IisOps.Infrastructure;

internal sealed class MemoryDeployPaths : IDeployPathStore
{
    private readonly List<DeployItem> _items = [];
    private long _nextId = 1;

    public IReadOnlyList<DeployItem> All() => _items.OrderBy(item => item.SiteName).ThenBy(item => item.Sort).ThenBy(item => item.Id).ToArray();

    public IReadOnlyList<DeployItem> ForSite(long siteId) =>
        _items.Where(item => item.SiteId == siteId).OrderBy(item => item.Sort).ThenBy(item => item.Id).ToArray();

    public DeployItem? FindItem(long id) => _items.FirstOrDefault(item => item.Id == id);

    public TargetSave Save(long id, long siteId, string siteName, DeployTarget target)
    {
        if (!DeployTargetRules.TryOne(target, out var cleaned, out var error))
        {
            return new TargetSave(0, error);
        }

        if (id == 0 && siteId == 0)
        {
            return new TargetSave(0, "找不到这个站点。");
        }

        var index = id > 0 ? _items.FindIndex(item => item.Id == id) : -1;
        if (id > 0 && index < 0)
        {
            return new TargetSave(0, "没有这条部署项。");
        }

        if (index >= 0)
        {
            if (siteId != 0 && _items[index].SiteId != siteId)
            {
                return new TargetSave(0, "没有这条部署项。");
            }

            siteId = _items[index].SiteId;
        }

        var currentId = index < 0 ? 0 : _items[index].Id;
        if (_items.Any(item => item.SiteId == siteId && item.Id != currentId && DeployTargetRules.Same(item.Name, cleaned.Name)))
        {
            return new TargetSave(0, "部署项名称不能重复。");
        }

        if (index < 0)
        {
            var created = new DeployItem(_nextId++, siteId, siteName, cleaned.Name, cleaned.Path, cleaned.Restart, cleaned.Sort, cleaned.VersionRule);
            _items.Add(created);
            return new TargetSave(created.Id, null);
        }

        var current = _items[index];
        _items[index] = current with
        {
            SiteName = siteName,
            Name = cleaned.Name,
            Path = cleaned.Path,
            Restart = cleaned.Restart,
            Sort = cleaned.Sort,
            VersionRule = cleaned.VersionRule,
        };
        return new TargetSave(current.Id, null);
    }

    public string? Reorder(IReadOnlyList<TargetOrder> items)
    {
        if (items is null || items.Count == 0)
        {
            return null;
        }

        if (items.Any(item => item.Id <= 0) || items.Select(item => item.Id).Distinct().Count() != items.Count)
        {
            return "没有这条部署项。";
        }

        var rows = items.Select(item => _items.FindIndex(row => row.Id == item.Id)).ToArray();
        if (rows.Any(index => index < 0))
        {
            return "没有这条部署项。";
        }

        var siteId = _items[rows[0]].SiteId;
        if (rows.Any(index => _items[index].SiteId != siteId))
        {
            return "这些部署项不属于同一个站点。";
        }

        for (var i = 0; i < items.Count; i++)
        {
            _items[rows[i]] = _items[rows[i]] with { Sort = items[i].Sort };
        }

        return null;
    }

    public bool Delete(long id)
    {
        var index = _items.FindIndex(item => item.Id == id);
        if (index < 0)
        {
            return false;
        }

        _items.RemoveAt(index);
        return true;
    }
}
