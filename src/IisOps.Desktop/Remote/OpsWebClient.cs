using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Text.Json;
using IisOps.Core;

namespace IisOps.Desktop.Remote;

public sealed class RemoteException : Exception
{
    public RemoteException(string message, Exception? inner = null)
        : base(message, inner)
    {
    }
}

public sealed record ServerFacts(string Web, string Service, string MachineName, DateTimeOffset StartedAt, int ChunkBytes);

/// <summary>桌面端到 IisOps.Web 的 HTTP 客户端。用 Web 的帐号登录，会话过期时自动重新登录一次。</summary>
public sealed class OpsWebClient : IDisposable
{
    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private static readonly TimeSpan CallTimeout = TimeSpan.FromMinutes(5);
    private readonly HttpClient _http;
    private readonly string _email;
    private readonly string _password;
    private readonly SemaphoreSlim _login = new(1, 1);
    private bool _signedIn;

    public OpsWebClient(Uri address, string email, string password)
    {
        Address = address;
        _email = email;
        _password = password;
        _http = new HttpClient(new HttpClientHandler { CookieContainer = new CookieContainer(), UseCookies = true })
        {
            BaseAddress = address,
            Timeout = Timeout.InfiniteTimeSpan,
        };
    }

    public Uri Address { get; }

    public string Email => _email;

    public async Task<ServerFacts> ConnectAsync(CancellationToken cancellationToken)
    {
        await LoginAsync(cancellationToken).ConfigureAwait(false);
        return await GetAsync<ServerFacts>("api/service", cancellationToken).ConfigureAwait(false);
    }

    public Task<T> GetAsync<T>(string path, CancellationToken cancellationToken) =>
        SendJsonAsync<T>(() => new HttpRequestMessage(HttpMethod.Get, path), cancellationToken);

    /// <summary>读取纯文本。部署记录还没落盘时返回 null，不把 404 当成失败。</summary>
    public async Task<string?> GetTextIfPresentAsync(string path, CancellationToken cancellationToken)
    {
        if (!_signedIn)
        {
            await LoginAsync(cancellationToken).ConfigureAwait(false);
        }

        var response = await RawSendAsync(() => new HttpRequestMessage(HttpMethod.Get, path), HttpCompletionOption.ResponseContentRead, cancellationToken, null).ConfigureAwait(false);
        if (response.StatusCode == HttpStatusCode.Unauthorized)
        {
            response.Dispose();
            _signedIn = false;
            await LoginAsync(cancellationToken).ConfigureAwait(false);
            response = await RawSendAsync(() => new HttpRequestMessage(HttpMethod.Get, path), HttpCompletionOption.ResponseContentRead, cancellationToken, null).ConfigureAwait(false);
        }

        using (response)
        {
            if (response.StatusCode == HttpStatusCode.NotFound)
            {
                return null;
            }

            if (!response.IsSuccessStatusCode)
            {
                throw new RemoteException(await ErrorText(response, cancellationToken).ConfigureAwait(false));
            }

            return await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    public Task<T> PostAsync<T>(string path, object? body, CancellationToken cancellationToken) =>
        SendJsonAsync<T>(() => new HttpRequestMessage(HttpMethod.Post, path) { Content = JsonContent.Create(body, options: Json) }, cancellationToken);

    public async Task PutAsync(string path, object? body, CancellationToken cancellationToken)
    {
        using var response = await SendAsync(() => new HttpRequestMessage(HttpMethod.Put, path) { Content = JsonContent.Create(body, options: Json) }, HttpCompletionOption.ResponseContentRead, cancellationToken).ConfigureAwait(false);
    }

    public async Task DeleteAsync(string path, CancellationToken cancellationToken)
    {
        using var response = await SendAsync(() => new HttpRequestMessage(HttpMethod.Delete, path), HttpCompletionOption.ResponseContentRead, cancellationToken).ConfigureAwait(false);
    }

    public async Task PutBytesAsync(string path, byte[] buffer, int count, CancellationToken cancellationToken)
    {
        using var response = await SendAsync(
            () =>
            {
                var content = new ByteArrayContent(buffer, 0, count);
                content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/octet-stream");
                return new HttpRequestMessage(HttpMethod.Put, path) { Content = content };
            },
            HttpCompletionOption.ResponseContentRead,
            cancellationToken).ConfigureAwait(false);
    }

    /// <summary>读取逐行 JSON 的流式响应。调用方负责释放返回的响应。</summary>
    public Task<HttpResponseMessage> StreamAsync(string path, object? body, CancellationToken cancellationToken) =>
        SendAsync(
            () =>
            {
                var request = new HttpRequestMessage(HttpMethod.Post, path) { Content = JsonContent.Create(body, options: Json) };
                request.Headers.Accept.ParseAdd("application/x-ndjson");
                return request;
            },
            HttpCompletionOption.ResponseHeadersRead,
            cancellationToken,
            Timeout.InfiniteTimeSpan);

    public void Dispose()
    {
        _http.Dispose();
        _login.Dispose();
    }

    private async Task<T> SendJsonAsync<T>(Func<HttpRequestMessage> create, CancellationToken cancellationToken)
    {
        using var response = await SendAsync(create, HttpCompletionOption.ResponseContentRead, cancellationToken).ConfigureAwait(false);
        try
        {
            var value = await response.Content.ReadFromJsonAsync<T>(Json, cancellationToken).ConfigureAwait(false);
            return value ?? throw new RemoteException("IisOps.Web 返回了空内容。");
        }
        catch (JsonException ex)
        {
            throw new RemoteException("IisOps.Web 返回的内容无法识别。地址是否指向 IisOps.Web 站点？", ex);
        }
    }

    private async Task<HttpResponseMessage> SendAsync(
        Func<HttpRequestMessage> create,
        HttpCompletionOption completion,
        CancellationToken cancellationToken,
        TimeSpan? timeout = null)
    {
        if (!_signedIn)
        {
            await LoginAsync(cancellationToken).ConfigureAwait(false);
        }

        var response = await RawSendAsync(create, completion, cancellationToken, timeout).ConfigureAwait(false);
        if (response.StatusCode == HttpStatusCode.Unauthorized)
        {
            response.Dispose();
            _signedIn = false;
            await LoginAsync(cancellationToken).ConfigureAwait(false);
            response = await RawSendAsync(create, completion, cancellationToken, timeout).ConfigureAwait(false);
        }

        if (!response.IsSuccessStatusCode)
        {
            using (response)
            {
                throw new RemoteException(await ErrorText(response, cancellationToken).ConfigureAwait(false));
            }
        }

        return response;
    }

    private async Task LoginAsync(CancellationToken cancellationToken)
    {
        await _login.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            using var response = await RawSendAsync(
                () => new HttpRequestMessage(HttpMethod.Post, "api/login") { Content = JsonContent.Create(new { email = _email, password = _password }, options: Json) },
                HttpCompletionOption.ResponseContentRead,
                cancellationToken,
                null).ConfigureAwait(false);
            if (response.StatusCode == HttpStatusCode.Unauthorized)
            {
                throw new RemoteException("IisOps.Web 帐号或密码不对。");
            }

            if (!response.IsSuccessStatusCode)
            {
                throw new RemoteException(await ErrorText(response, cancellationToken).ConfigureAwait(false));
            }

            _signedIn = true;
        }
        finally
        {
            _login.Release();
        }
    }

    private async Task<HttpResponseMessage> RawSendAsync(
        Func<HttpRequestMessage> create,
        HttpCompletionOption completion,
        CancellationToken cancellationToken,
        TimeSpan? timeout)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var span = timeout ?? CallTimeout;
        if (span != Timeout.InfiniteTimeSpan)
        {
            limit.CancelAfter(span);
        }

        using var request = create();
        request.Headers.TryAddWithoutValidation(ServiceHub.TerminalHeader, TerminalKind.Desktop);
        try
        {
            return await _http.SendAsync(request, completion, limit.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (OperationCanceledException ex)
        {
            throw new RemoteException($"IisOps.Web 没有在 {span.TotalSeconds:0} 秒内响应：{Address}", ex);
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException)
        {
            throw new RemoteException($"连接不到 IisOps.Web：{Address}。{ex.Message}", ex);
        }
    }

    private static async Task<string> ErrorText(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        var status = $"HTTP {(int)response.StatusCode}";
        try
        {
            var text = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            using var document = JsonDocument.Parse(text);
            if (document.RootElement.ValueKind == JsonValueKind.Object
                && document.RootElement.TryGetProperty("message", out var message)
                && message.ValueKind == JsonValueKind.String)
            {
                return $"{message.GetString()}（{status}）";
            }
        }
        catch (Exception ex) when (ex is JsonException or IOException or HttpRequestException)
        {
        }

        return response.StatusCode switch
        {
            HttpStatusCode.NotFound => $"IisOps.Web 没有这个接口（{status}）。地址是否指向 IisOps.Web 站点，版本是否一致？",
            HttpStatusCode.Forbidden => $"当前帐号没有权限（{status}）。",
            HttpStatusCode.RequestEntityTooLarge => $"请求超过了 IIS 或 nginx 的大小限制（{status}）。",
            _ => $"IisOps.Web 返回 {status}。",
        };
    }

    internal static IisFailure Failure(Exception ex) =>
        new(IisErrorCodes.ServiceUnavailable, IisErrorCodes.Name(IisErrorCodes.ServiceUnavailable), ex.Message);
}
