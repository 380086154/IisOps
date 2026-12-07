using IisOps.Core;

namespace IisOps.Service;

/// <summary>
/// 部署项整表放在内存里。写入后立即失效；本机桌面端也可能直接写同一个库，所以另有一个短期过期时间。
/// </summary>
public sealed class CachedDeployPaths : IDeployPathStore
{
    private readonly IDeployPathStore _inner;
    private readonly TimeSpan _lifetime;
    private readonly Lock _gate = new();
    private IReadOnlyList<DeployItem>? _rows;
    private DateTimeOffset _readAt;

    public CachedDeployPaths(IDeployPathStore inner, TimeSpan lifetime)
    {
        _inner = inner;
        _lifetime = lifetime;
    }

    public IReadOnlyList<DeployItem> All()
    {
        lock (_gate)
        {
            if (_rows is not null && DateTimeOffset.UtcNow - _readAt < _lifetime)
            {
                return _rows;
            }
        }

        return Reload();
    }

    /// <summary>给后台对账用，不看过期时间，读完后同时刷新内存表。</summary>
    public IReadOnlyList<DeployItem> Reload()
    {
        var rows = _inner.All();
        lock (_gate)
        {
            _rows = rows;
            _readAt = DateTimeOffset.UtcNow;
        }

        return rows;
    }

    public IReadOnlyList<DeployItem> ForSite(long siteId) =>
        All().Where(item => item.SiteId == siteId).OrderBy(item => item.Sort).ThenBy(item => item.Id).ToArray();

    public DeployItem? FindItem(long id) => _inner.FindItem(id);

    public TargetSave Save(long id, long siteId, string siteName, DeployTarget target)
    {
        var saved = _inner.Save(id, siteId, siteName, target);
        if (saved.Error is null)
        {
            Invalidate();
        }

        return saved;
    }

    public string? Reorder(IReadOnlyList<TargetOrder> items)
    {
        var error = _inner.Reorder(items);
        if (error is null)
        {
            Invalidate();
        }

        return error;
    }

    public bool Delete(long id)
    {
        var removed = _inner.Delete(id);
        if (removed)
        {
            Invalidate();
        }

        return removed;
    }

    public void Invalidate()
    {
        lock (_gate)
        {
            _rows = null;
        }
    }
}
