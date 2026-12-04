namespace IisOps.Core;

public sealed record SnapshotRead(IisSnapshot? Snapshot, bool Stale, bool FromCache, IisFailure? Error);

public sealed class SnapshotCache
{
    private readonly IIisStatusProvider _provider;
    private readonly TimeSpan _interval;
    private readonly Func<DateTimeOffset> _clock;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private IisSnapshot? _snapshot;
    private DateTimeOffset _fetchedAt;
    private Task<IisSnapshot>? _inflight;
    private bool _dirty;

    public SnapshotCache(IIisStatusProvider provider, TimeSpan? interval = null, Func<DateTimeOffset>? clock = null)
    {
        _provider = provider;
        _interval = interval ?? TimeSpan.FromSeconds(5);
        _clock = clock ?? (() => DateTimeOffset.UtcNow);
    }

    public Task<SnapshotRead> ReadAsync(bool force, CancellationToken cancellationToken) => ReadAsync(force, null, cancellationToken);

    /// <summary>
    /// 同一时刻只有一次真正的采集，其余调用等同一个结果。maxAge 比默认间隔短时按 maxAge 判断是否过期。
    /// </summary>
    public async Task<SnapshotRead> ReadAsync(bool force, TimeSpan? maxAge, CancellationToken cancellationToken)
    {
        var limit = maxAge is { } age && age < _interval ? age : _interval;
        Task<IisSnapshot> flight;
        await _gate.WaitAsync(cancellationToken);
        try
        {
            if (!force && !_dirty && _snapshot is not null && _clock() - _fetchedAt < limit)
            {
                return new SnapshotRead(_snapshot, false, true, null);
            }

            _inflight ??= ReadCoreAsync();
            flight = _inflight;
        }
        finally
        {
            _gate.Release();
        }

        try
        {
            var snapshot = await flight.WaitAsync(cancellationToken);
            return new SnapshotRead(snapshot, false, false, null);
        }
        catch (IisCollectionException ex)
        {
            if (_snapshot is null)
            {
                return new SnapshotRead(null, false, false, ex.Failure);
            }

            return new SnapshotRead(_snapshot, true, false, ex.Failure);
        }
    }

    /// <summary>站点状态变了（启停、部署）。下一次读取重新采集，失败时仍可沿用旧快照。</summary>
    public void Invalidate()
    {
        _gate.Wait();
        try
        {
            _dirty = true;
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task<IisSnapshot> ReadCoreAsync()
    {
        try
        {
            var snapshot = await _provider.GetSnapshotAsync().ConfigureAwait(false);
            await _gate.WaitAsync().ConfigureAwait(false);
            try
            {
                _snapshot = snapshot;
                _fetchedAt = _clock();
                _dirty = false;
            }
            finally
            {
                _gate.Release();
            }

            return snapshot;
        }
        finally
        {
            await _gate.WaitAsync().ConfigureAwait(false);
            try
            {
                _inflight = null;
            }
            finally
            {
                _gate.Release();
            }
        }
    }
}
