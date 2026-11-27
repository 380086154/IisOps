using IisOps.Core;

namespace IisOps.Web;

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

    public SnapshotCache(IIisStatusProvider provider, TimeSpan? interval = null, Func<DateTimeOffset>? clock = null)
    {
        _provider = provider;
        _interval = interval ?? TimeSpan.FromSeconds(5);
        _clock = clock ?? (() => DateTimeOffset.UtcNow);
    }

    public async Task<SnapshotRead> ReadAsync(bool force, CancellationToken cancellationToken)
    {
        Task<IisSnapshot> flight;
        await _gate.WaitAsync(cancellationToken);
        try
        {
            if (!force && _snapshot is not null && _clock() - _fetchedAt < _interval)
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
