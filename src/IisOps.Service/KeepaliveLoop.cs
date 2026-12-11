using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.Http;
using System.Net.NetworkInformation;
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
    private readonly Dictionary<string, ChangeEntry<KeepaliveRow>> _entries = new(StringComparer.Ordinal);
    private string _metaFingerprint = "";
    private long _metaRevision;
    private long _revision;
    private Task? _loop;
    private int _disposed;
    private DateTimeOffset _startedAt;
    private readonly ConcurrentDictionary<string, byte> _woken = new(StringComparer.Ordinal);
    private string[] _localAddresses = [];
    private DateTimeOffset _localAddressesAt = DateTimeOffset.MinValue;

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

        _startedAt = DateTimeOffset.UtcNow;
        _loop = Task.Run(() => RunAsync(_stop.Token));
    }

    public KeepaliveBoard Board()
    {
        lock (_gate)
        {
            return _board with { ServerNow = DateTimeOffset.UtcNow };
        }
    }

    public KeepaliveFeed Feed(bool full, long since)
    {
        lock (_gate)
        {
            var rows = new List<KeepaliveChangeRow>();
            foreach (var entry in _entries.Values
                .OrderBy(item => item.Value.SiteName, StringComparer.OrdinalIgnoreCase)
                .ThenBy(item => item.Value.AppPath, StringComparer.OrdinalIgnoreCase))
            {
                if (full)
                {
                    if (entry.Kind != ChangeKind.Deleted)
                    {
                        rows.Add(new KeepaliveChangeRow(ChangeKind.Current, entry.Revision, entry.Value));
                    }
                }
                else if (entry.Revision > since)
                {
                    rows.Add(new KeepaliveChangeRow(entry.Kind, entry.Revision, entry.Value));
                }
            }

            var paths = full || _metaRevision > since ? _board.Paths : null;
            return new KeepaliveFeed(
                _revision,
                full,
                _board.Enabled,
                _board.DefaultIntervalSeconds,
                DateTimeOffset.UtcNow,
                paths,
                rows);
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
                    // 系统重启或服务再次启动后，池往往是 Idle。窗口内第一次见到就立刻排进队列，限速仍由下面的名额控制。
                    if (saved.Enabled && KeepaliveRules.WakeOnStart(_startedAt, now, _woken.ContainsKey(key)))
                    {
                        _woken.TryAdd(key, 0);
                        if (pin.NextDue is null || pin.NextDue > now)
                        {
                            pin = pin with { NextDue = now };
                            _database.SaveKeepalivePin(pin);
                        }
                    }
                    else if (pin.NextDue is null)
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

                    var via = string.IsNullOrEmpty(choice.Value.Host) ? pin.Via : null;
                    var url = pin.Identified
                        ? KeepaliveRules.Address(choice.Value, KeepaliveRules.JoinPath(appPath, pin.Probe ?? "/"), via).ToString()
                        : null;
                    _last.TryGetValue(key, out var last);
                    rows.Add(new KeepaliveRow(
                        site.Id,
                        site.Name,
                        appPath,
                        app.PoolName,
                        app.Status.ToString(),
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
            PublishDiffLocked(saved.Enabled, saved.IntervalSeconds, saved.Paths, rows);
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
            var probes = attempt.Paths.Append("/").ToArray();
            KeepaliveObservation? last = null;
            string? chosenProbe = null;
            string? chosenVia = null;
            var matched = false;

            if (attempt.Pin.Identified)
            {
                var knownVia = string.IsNullOrEmpty(attempt.Choice.Host) ? attempt.Pin.Via : null;
                var (observation, hit) = await RequestAsync(attempt, attempt.Pin.Probe ?? "/", knownVia, getIfNotMatched: false).ConfigureAwait(false);
                last = observation;
                if (hit)
                {
                    chosenProbe = attempt.Pin.Probe ?? "/";
                    chosenVia = knownVia;
                    matched = true;
                }
            }

            if (!matched)
            {
                foreach (var host in KeepaliveRules.HostAttempts(attempt.Choice.Host, LocalAddresses()))
                {
                    var via = string.IsNullOrEmpty(attempt.Choice.Host) ? host : null;
                    foreach (var probe in probes)
                    {
                        var (observation, hit) = await RequestAsync(attempt, probe, via, getIfNotMatched: true).ConfigureAwait(false);
                        last = observation;
                        if (!hit)
                        {
                            continue;
                        }

                        chosenProbe = string.IsNullOrWhiteSpace(probe) ? "/" : probe;
                        chosenVia = via;
                        matched = true;
                        break;
                    }

                    if (matched)
                    {
                        break;
                    }
                }
            }

            var finished = DateTimeOffset.UtcNow;
            if (matched)
            {
                _database.SaveKeepalivePin(attempt.Pin with
                {
                    Probe = chosenProbe,
                    Via = chosenVia,
                    Identified = true,
                    NextDue = finished.AddSeconds(attempt.EffectiveSeconds),
                });
            }
            else
            {
                _database.SaveKeepalivePin(attempt.Pin with
                {
                    Probe = null,
                    Via = null,
                    Identified = false,
                    NextDue = finished.AddSeconds(attempt.EffectiveSeconds),
                });
            }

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

    /// <summary>
    /// 先发 OPTIONS。只要这次响应是站点进程写的（包括 400、404），就记下该地址，不再发 GET。
    /// 预检没连上时才补一次 GET。HTTP.sys 因主机名无效拒掉时，同一地址的 GET 也进不去，直接换下一个地址。
    /// </summary>
    private async Task<(KeepaliveObservation Observation, bool Matched)> RequestAsync(Attempt attempt, string probe, string? via, bool getIfNotMatched)
    {
        var uri = KeepaliveRules.Address(attempt.Choice, KeepaliveRules.JoinPath(attempt.AppPath, probe), via);
        var preflight = await OnceAsync(uri, HttpMethod.Options).ConfigureAwait(false);
        if (KeepaliveRules.ReachedApplication(preflight.Ok, preflight.Status, preflight.Body)
            || !getIfNotMatched
            || KeepaliveRules.RejectedByHostname(preflight.Status, preflight.Body))
        {
            return (preflight, KeepaliveRules.ReachedApplication(preflight.Ok, preflight.Status, preflight.Body));
        }

        var get = await OnceAsync(uri, HttpMethod.Get).ConfigureAwait(false);
        return (get, KeepaliveRules.ReachedApplication(get.Ok, get.Status, get.Body));
    }

    private async Task<KeepaliveObservation> OnceAsync(Uri uri, HttpMethod method)
    {
        var watch = Stopwatch.StartNew();
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token);
        limit.CancelAfter(TimeSpan.FromSeconds(KeepaliveRules.RequestTimeoutSeconds));
        try
        {
            using var request = new HttpRequestMessage(method, uri);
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

    private void PublishDiffLocked(bool enabled, int defaultIntervalSeconds, IReadOnlyList<string> paths, IReadOnlyList<KeepaliveRow> rows)
    {
        var metaFingerprint = string.Create(
            System.Globalization.CultureInfo.InvariantCulture,
            $"{enabled}\u001f{defaultIntervalSeconds}\u001f{string.Join('\u001e', paths)}");
        var metaChanged = !string.Equals(_metaFingerprint, metaFingerprint, StringComparison.Ordinal);

        var incoming = new Dictionary<string, (KeepaliveRow Row, string Fingerprint)>(rows.Count, StringComparer.Ordinal);
        foreach (var row in rows)
        {
            incoming[Key(row.SiteId, row.AppPath)] = (row, RowFingerprint(row));
        }

        var changedKeys = new List<string>();
        foreach (var pair in incoming)
        {
            if (_entries.TryGetValue(pair.Key, out var existing)
                && existing.Kind != ChangeKind.Deleted
                && string.Equals(existing.Fingerprint, pair.Value.Fingerprint, StringComparison.Ordinal))
            {
                continue;
            }

            var kind = !_entries.ContainsKey(pair.Key) || _entries[pair.Key].Kind == ChangeKind.Deleted
                ? ChangeKind.Added
                : ChangeKind.Updated;
            _entries[pair.Key] = new ChangeEntry<KeepaliveRow>(pair.Value.Row, kind, 0, pair.Value.Fingerprint);
            changedKeys.Add(pair.Key);
        }

        foreach (var key in _entries.Keys.ToArray())
        {
            if (incoming.ContainsKey(key))
            {
                continue;
            }

            var existing = _entries[key];
            if (existing.Kind == ChangeKind.Deleted)
            {
                continue;
            }

            _entries[key] = new ChangeEntry<KeepaliveRow>(existing.Value, ChangeKind.Deleted, 0, existing.Fingerprint);
            changedKeys.Add(key);
        }

        if (!metaChanged && changedKeys.Count == 0 && _revision > 0)
        {
            return;
        }

        _revision++;
        if (metaChanged || _metaRevision == 0)
        {
            _metaFingerprint = metaFingerprint;
            _metaRevision = _revision;
        }

        foreach (var key in changedKeys)
        {
            _entries[key] = _entries[key] with { Revision = _revision };
        }
    }

    private static string RowFingerprint(KeepaliveRow row) =>
        string.Create(
            System.Globalization.CultureInfo.InvariantCulture,
            $"{row.SiteId}\u001f{row.SiteName}\u001f{row.AppPath}\u001f{row.Pool}\u001f{row.SiteStatus}\u001f{row.Url}\u001f{row.Host}\u001f{row.Identified}\u001f{row.IntervalSeconds}\u001f{row.EffectiveSeconds}\u001f{row.Shortened}\u001f{row.IdleSeconds}\u001f{row.NextDue?.UtcTicks}\u001f{row.Phase}\u001f{row.Last?.At.UtcTicks}\u001f{row.Last?.Status}\u001f{row.Last?.Milliseconds}\u001f{row.Last?.Ok}\u001f{row.Last?.Error}\u001f{row.Last?.Body}");

    private IReadOnlyList<string> LocalAddresses()
    {
        var now = DateTimeOffset.UtcNow;
        if (now - _localAddressesAt < TimeSpan.FromSeconds(30))
        {
            return _localAddresses;
        }

        var found = new List<string>();
        try
        {
            foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (nic.OperationalStatus != OperationalStatus.Up || nic.NetworkInterfaceType == NetworkInterfaceType.Loopback)
                {
                    continue;
                }

                foreach (var unicast in nic.GetIPProperties().UnicastAddresses)
                {
                    var address = unicast.Address;
                    if (address.AddressFamily != AddressFamily.InterNetwork || IPAddress.IsLoopback(address))
                    {
                        continue;
                    }

                    var text = address.ToString();
                    if (text.StartsWith("169.254.", StringComparison.Ordinal) || found.Contains(text, StringComparer.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    found.Add(text);
                }
            }
        }
        catch (Exception ex)
        {
            _log.WriteException(ex);
        }

        _localAddresses = found.ToArray();
        _localAddressesAt = now;
        return _localAddresses;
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
                    // 主机名仍走回环，由 Host 头选站点。IP 必须真的连到那块网卡，否则 HTTP.sys 会按目标地址拒掉。
                    var host = context.DnsEndPoint.Host;
                    var address = IPAddress.TryParse(host, out var parsed) ? parsed : IPAddress.Loopback;
                    await socket.ConnectAsync(address, context.DnsEndPoint.Port, cancellationToken).ConfigureAwait(false);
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
