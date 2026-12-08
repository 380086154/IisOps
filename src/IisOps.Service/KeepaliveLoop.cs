using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.Http;
using System.Net.Security;
using System.Net.Sockets;
using IisOps.Core;
using IisOps.Data;

namespace IisOps.Service;

/// <summary>
/// 按站点现状排期并在后台发出保活请求。某一发的耗时只占用它自己的名额，不挡住其他站点。
/// </summary>
public sealed class KeepaliveLoop : IDisposable
{
    private readonly IisRuntime _runtime;
    private readonly OpsDatabase _database;
    private readonly FileLog _log;
    private readonly CancellationTokenSource _stop = new();
    private readonly SemaphoreSlim _slots = new(4);
    private readonly ConcurrentDictionary<string, byte> _flying = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, KeepaliveObservation> _last = new(StringComparer.Ordinal);
    private readonly object _gate = new();
    private HttpClient? _http;
    private KeepaliveBoard _board = new(true, KeepaliveRules.DefaultIntervalSeconds, DateTimeOffset.UtcNow, [], []);
    private Task? _loop;
    private int _disposed;

    public KeepaliveLoop(IisRuntime runtime, OpsDatabase database, FileLog log)
    {
        _runtime = runtime;
        _database = database;
        _log = log;
    }

    public void Start()
    {
        if (Volatile.Read(ref _disposed) != 0 || _loop is not null)
        {
            return;
        }

        _loop = Task.Run(() => RunAsync(_stop.Token));
    }

    public KeepaliveBoard Board()
    {
        lock (_gate)
        {
            return _board with { ServerNow = DateTimeOffset.UtcNow };
        }
    }

    public void SetEnabled(bool enabled) => _database.SaveKeepaliveEnabled(enabled);

    public string? SetPaths(IReadOnlyList<string> paths) =>
        _database.SaveKeepalivePaths(paths) ? null : "keepalive.path";

    public string? SetInterval(long siteId, string appPath, int? seconds) =>
        _database.SaveKeepaliveInterval(siteId, appPath, seconds) ? null : "keepalive.interval";

    public void ProbeNow(long siteId, string appPath) => Touch(siteId, appPath, identified: null, due: DateTimeOffset.UtcNow);

    public void Reidentify(long siteId, string appPath) => Touch(siteId, appPath, identified: false, due: DateTimeOffset.UtcNow);

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        _stop.Cancel();
        try
        {
            _loop?.Wait(TimeSpan.FromSeconds(2));
        }
        catch (AggregateException)
        {
        }

        _http?.Dispose();
        _slots.Dispose();
        _stop.Dispose();
    }

    private async Task RunAsync(CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            try
            {
                await TickAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                _log.WriteException(ex);
            }

            try
            {
                await Task.Delay(TimeSpan.FromSeconds(1), cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }
    }

    private Task TickAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var saved = _database.ReadKeepalive();
        var read = _runtime.Published();
        var now = DateTimeOffset.UtcNow;
        var rows = new List<KeepaliveRow>();
        var launch = new List<Attempt>();
        if (read.Snapshot is not null)
        {
            var pools = read.Snapshot.ApplicationPools.ToDictionary(pool => pool.Name, StringComparer.OrdinalIgnoreCase);
            var pins = saved.Pins.ToDictionary(pin => Key(pin.SiteId, pin.AppPath), StringComparer.Ordinal);
            foreach (var site in read.Snapshot.Sites.OrderBy(site => site.Name, StringComparer.OrdinalIgnoreCase))
            {
                if (!string.Equals(site.RawState, "Started", StringComparison.OrdinalIgnoreCase) || !site.BindingsRead)
                {
                    continue;
                }

                var choice = KeepaliveRules.Choose(site.Bindings.Select(binding => (binding.Protocol, binding.Information)));
                if (choice is null)
                {
                    continue;
                }

                foreach (var app in site.Applications.OrderBy(app => app.Path, StringComparer.OrdinalIgnoreCase))
                {
                    if (app.Status is DisplayStatus.Stopped or DisplayStatus.Stopping or DisplayStatus.Starting)
                    {
                        continue;
                    }

                    if (!pools.TryGetValue(app.PoolName, out var pool) || !string.Equals(pool.RawState, "Started", StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    var appPath = string.IsNullOrWhiteSpace(app.Path) ? "/" : app.Path;
                    var key = Key(site.Id, appPath);
                    pins.TryGetValue(key, out var pin);
                    pin ??= new KeepalivePinState(site.Id, appPath, null, false, null, null);
                    if (pin.NextDue is null)
                    {
                        pin = pin with { NextDue = now.AddSeconds(Stagger(site.Id, appPath)) };
                        _database.SaveKeepalivePin(pin);
                    }

                    var configured = pin.IntervalSeconds ?? saved.IntervalSeconds;
                    var idle = pool.IdleTimeout;
                    var effective = KeepaliveRules.EffectiveSeconds(configured, idle);
                    var idleSeconds = idle is TimeSpan idleFor && idleFor > TimeSpan.Zero ? (int)idleFor.TotalSeconds : (int?)null;
                    var sending = _flying.ContainsKey(key);
                    if (saved.Enabled && !read.Stale && !sending && pin.NextDue <= now && launch.Count < 2 && _flying.TryAdd(key, 0))
                    {
                        launch.Add(new Attempt(key, site.Id, appPath, choice.Value, saved.Paths, pin, effective));
                        sending = true;
                    }

                    var url = pin.Identified
                        ? KeepaliveRules.Address(choice.Value, KeepaliveRules.JoinPath(appPath, pin.Probe ?? "/")).ToString()
                        : null;
                    _last.TryGetValue(key, out var last);
                    rows.Add(new KeepaliveRow(
                        site.Id,
                        site.Name,
                        appPath,
                        app.PoolName,
                        url,
                        choice.Value.Host,
                        pin.Identified,
                        configured,
                        effective,
                        effective < configured,
                        idleSeconds,
                        pin.NextDue,
                        !saved.Enabled ? "paused" : sending ? "sending" : "scheduled",
                        last));
                }
            }
        }

        lock (_gate)
        {
            _board = new KeepaliveBoard(saved.Enabled, saved.IntervalSeconds, now, saved.Paths, rows);
        }

        foreach (var attempt in launch)
        {
            _ = Task.Run(() => SendAsync(attempt), CancellationToken.None);
        }

        return Task.CompletedTask;
    }

    private async Task SendAsync(Attempt attempt)
    {
        await _slots.WaitAsync(_stop.Token).ConfigureAwait(false);
        try
        {
            var probes = attempt.Pin.Identified
                ? new[] { attempt.Pin.Probe ?? "/" }
                : attempt.Paths.Append("/").ToArray();
            KeepaliveObservation? last = null;
            string? chosen = attempt.Pin.Identified ? attempt.Pin.Probe ?? "/" : null;
            foreach (var probe in probes)
            {
                var uri = KeepaliveRules.Address(attempt.Choice, KeepaliveRules.JoinPath(attempt.AppPath, probe));
                last = await OnceAsync(uri).ConfigureAwait(false);
                if (attempt.Pin.Identified)
                {
                    break;
                }

                if (last.Status is int status && KeepaliveRules.Succeeded(status))
                {
                    chosen = string.IsNullOrWhiteSpace(probe) ? "/" : probe;
                    break;
                }

                if (probe == "/")
                {
                    chosen = "/";
                    break;
                }
            }

            chosen ??= "/";
            var finished = DateTimeOffset.UtcNow;
            _database.SaveKeepalivePin(attempt.Pin with
            {
                Probe = chosen,
                Identified = true,
                NextDue = finished.AddSeconds(attempt.EffectiveSeconds),
            });
            if (last is not null)
            {
                _last[attempt.Key] = last;
            }
        }
        catch (OperationCanceledException) when (_stop.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            _log.WriteException(ex);
        }
        finally
        {
            _flying.TryRemove(attempt.Key, out _);
            _slots.Release();
        }
    }

    private async Task<KeepaliveObservation> OnceAsync(Uri uri)
    {
        var watch = Stopwatch.StartNew();
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token);
        limit.CancelAfter(TimeSpan.FromSeconds(KeepaliveRules.RequestTimeoutSeconds));
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, uri);
            using var response = await Http().SendAsync(request, HttpCompletionOption.ResponseHeadersRead, limit.Token).ConfigureAwait(false);
            var body = await ReadBodyAsync(response, limit.Token).ConfigureAwait(false);
            return new KeepaliveObservation(DateTimeOffset.UtcNow, uri.ToString(), (int)response.StatusCode, watch.ElapsedMilliseconds, true, null, body);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or IOException)
        {
            var reason = ex is TaskCanceledException ? "timeout" : ex.Message;
            if (reason.Length > 180)
            {
                reason = reason[..180];
            }

            return new KeepaliveObservation(DateTimeOffset.UtcNow, uri.ToString(), null, watch.ElapsedMilliseconds, false, reason, null);
        }
    }

    private static async Task<string?> ReadBodyAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        var buffer = new byte[640];
        var read = await stream.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);
        if (read == 0)
        {
            return null;
        }

        var text = System.Text.Encoding.UTF8.GetString(buffer, 0, read).Replace('\r', ' ').Replace('\n', ' ').Trim();
        return text.Length <= 500 ? text : text[..500];
    }

    private void Touch(long siteId, string appPath, bool? identified, DateTimeOffset due)
    {
        var saved = _database.ReadKeepalive();
        var pin = saved.Pins.FirstOrDefault(item => item.SiteId == siteId && item.AppPath == appPath)
            ?? new KeepalivePinState(siteId, appPath, null, false, null, null);
        if (identified == false)
        {
            pin = pin with { Probe = null, Identified = false };
        }

        _database.SaveKeepalivePin(pin with { NextDue = due });
    }

    private static string Key(long siteId, string appPath) => siteId.ToString(System.Globalization.CultureInfo.InvariantCulture) + "\n" + appPath;

    private static int Stagger(long siteId, string appPath)
    {
        var hash = HashCode.Combine(siteId, StringComparer.OrdinalIgnoreCase.GetHashCode(appPath));
        return 1 + (hash & 0x7fffffff) % 15;
    }

    private HttpClient Http() => _http ??= new HttpClient(CreateHandler(), disposeHandler: true) { Timeout = Timeout.InfiniteTimeSpan };

    private static SocketsHttpHandler CreateHandler()
    {
        var handler = new SocketsHttpHandler
        {
            ConnectCallback = static async (context, cancellationToken) =>
            {
                var socket = new Socket(SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
                try
                {
                    await socket.ConnectAsync(IPAddress.Loopback, context.DnsEndPoint.Port, cancellationToken).ConfigureAwait(false);
                    return new NetworkStream(socket, ownsSocket: true);
                }
                catch
                {
                    socket.Dispose();
                    throw;
                }
            },
            PooledConnectionLifetime = TimeSpan.FromMinutes(2),
        };
        handler.SslOptions.RemoteCertificateValidationCallback = static (_, _, _, _) => true;
        return handler;
    }

    private sealed record Attempt(
        string Key,
        long SiteId,
        string AppPath,
        BindingChoice Choice,
        IReadOnlyList<string> Paths,
        KeepalivePinState Pin,
        int EffectiveSeconds);
}
