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
            // docker stats 每 2 秒刷新一次，maxAge 小于刷新间隔才能算出 CPU 增量；服务端会合并多个终端的同一次采集。
            result = await _client.GetAsync<SnapshotResult>("api/snapshot?maxAge=1", cancellationToken).ConfigureAwait(false);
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
