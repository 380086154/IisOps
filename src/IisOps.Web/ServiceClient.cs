using System.Net.WebSockets;
using System.Runtime.CompilerServices;
using IisOps.Core;
using Microsoft.AspNetCore.SignalR.Client;

namespace IisOps.Web;

public sealed class ServiceUnavailableException : Exception
{
    public ServiceUnavailableException(Exception? inner = null)
        : base(IisFailure.For(IisErrorCodes.ServiceUnavailable).Message, inner)
    {
    }
}

/// <summary>到 IisOps.Service 的单条 SignalR 连接。整个 Web 进程共用，断线后自动重连。</summary>
public sealed class ServiceClient : IAsyncDisposable
{
    private static readonly TimeSpan ConnectWait = TimeSpan.FromSeconds(5);
    private readonly HubConnection _connection;
    private readonly FileLog _log;
    private readonly SemaphoreSlim _gate = new(1, 1);

    public ServiceClient(string url, string? key, FileLog log)
    {
        _log = log;
        Address = new Uri(new Uri(url.TrimEnd('/') + "/"), ServiceHub.Path.TrimStart('/'));
        _connection = new HubConnectionBuilder()
            .WithUrl(Address, options =>
            {
                if (!string.IsNullOrEmpty(key))
                {
                    options.Headers[ServiceHub.KeyHeader] = key;
                }
            })
            .WithAutomaticReconnect(new ForeverRetry())
            .Build();
        _connection.ServerTimeout = TimeSpan.FromMinutes(5);
        _connection.Reconnecting += error =>
        {
            _log.Write("Warning", "Service", $"连接中断，正在重连。{error?.GetType().Name}");
            return Task.CompletedTask;
        };
        _connection.Reconnected += _ =>
        {
            _log.Write("Information", "Service", "已重新连接");
            return Task.CompletedTask;
        };
    }

    public Uri Address { get; }

    public bool Connected => _connection.State == HubConnectionState.Connected;

    public async Task<T> InvokeAsync<T>(string method, object?[] args, CancellationToken cancellationToken)
    {
        await EnsureAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            return await _connection.InvokeCoreAsync<T>(method, args, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (IsTransport(ex) && !cancellationToken.IsCancellationRequested)
        {
            throw new ServiceUnavailableException(ex);
        }
    }

    public async Task InvokeAsync(string method, object?[] args, CancellationToken cancellationToken)
    {
        await EnsureAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await _connection.InvokeCoreAsync(method, args, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (IsTransport(ex) && !cancellationToken.IsCancellationRequested)
        {
            throw new ServiceUnavailableException(ex);
        }
    }

    public async IAsyncEnumerable<T> StreamAsync<T>(string method, object?[] args, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        await EnsureAsync(cancellationToken).ConfigureAwait(false);
        var stream = _connection.StreamAsyncCore<T>(method, args, cancellationToken);
        await foreach (var item in stream.ConfigureAwait(false))
        {
            yield return item;
        }
    }

    public async ValueTask DisposeAsync()
    {
        await _connection.DisposeAsync().ConfigureAwait(false);
        _gate.Dispose();
    }

    private async Task EnsureAsync(CancellationToken cancellationToken)
    {
        if (_connection.State == HubConnectionState.Connected)
        {
            return;
        }

        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_connection.State == HubConnectionState.Disconnected)
            {
                try
                {
                    using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                    limit.CancelAfter(ConnectWait);
                    await _connection.StartAsync(limit.Token).ConfigureAwait(false);
                    _log.Write("Information", "Service", $"已连接 {Address}");
                    return;
                }
                catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
                {
                    _log.Write("Error", "Service", $"连接失败 {Address} {ex.GetType().Name}");
                    throw new ServiceUnavailableException(ex);
                }
            }
        }
        finally
        {
            _gate.Release();
        }

        var deadline = DateTime.UtcNow + ConnectWait;
        while (_connection.State != HubConnectionState.Connected)
        {
            if (DateTime.UtcNow >= deadline)
            {
                throw new ServiceUnavailableException();
            }

            await Task.Delay(100, cancellationToken).ConfigureAwait(false);
        }
    }

    private static bool IsTransport(Exception ex) =>
        ex is IOException or HttpRequestException or WebSocketException or TimeoutException or TaskCanceledException
        || (ex is InvalidOperationException && ex is not ObjectDisposedException);

    private sealed class ForeverRetry : IRetryPolicy
    {
        public TimeSpan? NextRetryDelay(RetryContext retryContext) =>
            TimeSpan.FromSeconds(Math.Min(30, 1 << (int)Math.Min(retryContext.PreviousRetryCount, 5)));
    }
}
