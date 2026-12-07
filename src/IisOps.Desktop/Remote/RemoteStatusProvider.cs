using IisOps.Core;

namespace IisOps.Desktop.Remote;

/// <summary>从 IisOps.Web 读取服务端 IIS 快照。连不上时直接失败，不会退回本机数据。</summary>
public sealed class RemoteStatusProvider : IIisStatusProvider
{
    private readonly OpsWebClient _client;

    public RemoteStatusProvider(OpsWebClient client)
    {
        _client = client;
    }

    public string Source => "服务端 " + _client.Address;

    public async Task<IisSnapshot> GetSnapshotAsync(CancellationToken cancellationToken = default)
    {
        SnapshotResult result;
        try
        {
            // 服务端自己按 SnapshotSeconds 采集。这里只读已经发布的缓存，不再用 maxAge 逼它立刻再采一次。
            result = await _client.GetAsync<SnapshotResult>("api/snapshot", cancellationToken).ConfigureAwait(false);
        }
        catch (RemoteException ex)
        {
            throw new IisCollectionException(OpsWebClient.Failure(ex), ex);
        }

        if (result.Snapshot is null || result.Stale)
        {
            throw new IisCollectionException(result.Error ?? IisFailure.For(IisErrorCodes.Unexpected), partial: result.Snapshot);
        }

        return result.Snapshot;
    }
}
