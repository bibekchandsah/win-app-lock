using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace AppLock.Sync.Rtdb;

/// <summary>A REST call to the Realtime Database failed; the message is safe to show.</summary>
public sealed class RtdbException : Exception
{
    public RtdbException(string message, int statusCode = 0) : base(message)
    {
        StatusCode = statusCode;
    }

    public int StatusCode { get; }
}

/// <summary>
/// The transport the Sync engine is written against. Keeping it an interface lets the engine and the
/// device service be tested without a network, and keeps the REST/SSE details in one place.
/// </summary>
public interface IRtdbClient
{
    Task<JsonElement?> GetAsync(string path, CancellationToken ct = default);

    Task PutAsync(string path, object? value, CancellationToken ct = default);

    Task PatchAsync(string path, object value, CancellationToken ct = default);

    Task DeleteAsync(string path, CancellationToken ct = default);

    /// <summary>Streams a path until <paramref name="ct"/> is cancelled, reconnecting with backoff.</summary>
    Task WatchAsync(string path, Action<RtdbEvent> onEvent, CancellationToken ct = default);
}

/// <summary>
/// The Realtime Database REST client from spec 8.1: no SDK, only HTTPS, an IDF token per request and
/// a plain SSE stream. It reconnects with exponential backoff and jitter, asks for a fresh token on
/// <c>auth_revoked</c>, and never retries a write on its own (the caller decides).
/// </summary>
public sealed class RtdbClient : IRtdbClient, IDisposable
{
    public const string EventStreamAccept = "text/event-stream";

    private static readonly TimeSpan s_requestTimeout = TimeSpan.FromSeconds(30);

    private readonly Uri _baseUri;
    private readonly Func<CancellationToken, Task<string>> _tokenProvider;
    private readonly HttpClient _http;
    private readonly bool _ownsHttpClient;
    private readonly Func<TimeSpan, CancellationToken, Task> _delay;
    private readonly Func<Task>? _onAuthRevoked;
    private readonly Func<CancellationToken, Task>? _refreshToken;
    private readonly Action<long>? _bytesReceived;
    private readonly Action<string>? _log;

    public RtdbClient(
        Uri baseUri,
        Func<CancellationToken, Task<string>> tokenProvider,
        HttpClient? httpClient = null,
        Func<TimeSpan, CancellationToken, Task>? delay = null,
        Func<Task>? onAuthRevoked = null,
        Func<CancellationToken, Task>? refreshToken = null,
        Action<long>? bytesReceived = null,
        Action<string>? log = null)
    {
        _baseUri = baseUri ?? throw new ArgumentNullException(nameof(baseUri));
        _tokenProvider = tokenProvider ?? throw new ArgumentNullException(nameof(tokenProvider));
        _http = httpClient ?? new HttpClient();
        _ownsHttpClient = httpClient is null;
        _delay = delay ?? ((duration, ct) => Task.Delay(duration, ct));
        _onAuthRevoked = onAuthRevoked;
        _refreshToken = refreshToken;
        _bytesReceived = bytesReceived;
        _log = log;
    }

    // ---------------------------------------------------------------- writes and reads

    public async Task<JsonElement?> GetAsync(string path, CancellationToken ct = default)
    {
        using var response = await SendAuthorizedAsync(HttpMethod.Get, path, null, null, ct).ConfigureAwait(false);

        var text = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        _bytesReceived?.Invoke(System.Text.Encoding.UTF8.GetByteCount(text));
        if (string.IsNullOrWhiteSpace(text) || string.Equals(text.Trim(), "null", StringComparison.Ordinal))
        {
            return null;
        }

        try
        {
            using var document = JsonDocument.Parse(text);
            return document.RootElement.Clone();
        }
        catch (JsonException)
        {
            throw new RtdbException("The database returned something that is not JSON.", (int)response.StatusCode);
        }
    }

    public Task PutAsync(string path, object? value, CancellationToken ct = default) =>
        SendWriteAsync(HttpMethod.Put, path, value, ct);

    public Task PatchAsync(string path, object value, CancellationToken ct = default) =>
        SendWriteAsync(HttpMethod.Patch, path, value, ct);

    public Task DeleteAsync(string path, CancellationToken ct = default) =>
        SendWriteAsync(HttpMethod.Delete, path, null, ct);

    /// <summary>
    /// Reads a small allowed path and feeds the HTTP <c>Date</c> header to the clock. The header has
    /// one-second resolution, which is plenty for "is this command expired or from the future".
    /// </summary>
    public async Task<bool> SynchronizeClockAsync(string path, ServerClock clock, CancellationToken ct = default)
    {
        var sentAt = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

        using var response = await SendAuthorizedAsync(HttpMethod.Get, path, null, null, ct).ConfigureAwait(false);

        var receivedAt = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        var serverTime = response.Headers.Date?.ToUnixTimeMilliseconds();

        return serverTime is not null && clock.Observe(serverTime.Value, sentAt, receivedAt);
    }

    // ---------------------------------------------------------------- streaming

    public async Task WatchAsync(string path, Action<RtdbEvent> onEvent, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(onEvent);

        var attempt = 0;

        while (!ct.IsCancellationRequested)
        {
            try
            {
                var frameCount = await ReadStreamAsync(path, onEvent, ct).ConfigureAwait(false);
                if (frameCount > 0) attempt = 0;
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                return;
            }
            catch (RtdbAuthRevokedException)
            {
                // The token is gone; ask for a fresh one before the reconnect, otherwise the loop keeps
                // presenting the same dead token until the cached expiry passes.
                if (_onAuthRevoked is not null) await _onAuthRevoked().ConfigureAwait(false);
                await RefreshTokenAsync(ct).ConfigureAwait(false);
            }
            catch (RtdbException ex) when (ex.StatusCode is 401 or 403)
            {
                _log?.Invoke($"stream: {ex.Message}");
                await RefreshTokenAsync(ct).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is HttpRequestException or IOException or RtdbException or TaskCanceledException)
            {
                _log?.Invoke($"stream: {ex.Message}");
            }

            attempt++;

            try
            {
                await _delay(Backoff(attempt), ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return;
            }
        }
    }

    /// <summary>Backoff with jitter, capped at 30 s: 1, 2, 4, 8, 16, 30 seconds ± 50 %.</summary>
    public static TimeSpan Backoff(int attempt)
    {
        var capped = Math.Min(attempt, 6);
        var seconds = Math.Min(30d, Math.Pow(2, capped - 1));
        var jitter = 0.5 + Random.Shared.NextDouble();
        return TimeSpan.FromSeconds(Math.Max(0.5, seconds * jitter));
    }

    private async Task<int> ReadStreamAsync(string path, Action<RtdbEvent> onEvent, CancellationToken ct)
    {
        using var request = await CreateRequestAsync(HttpMethod.Get, path, ct, EventStreamAccept).ConfigureAwait(false);
        using var response = await _http
            .SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct)
            .ConfigureAwait(false);

        if (!response.IsSuccessStatusCode)
        {
            throw new RtdbException("The database refused the stream.", (int)response.StatusCode);
        }

        await using var stream = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        using var reader = new StreamReader(stream);

        var parser = new SseParser();
        var buffer = new char[4096];
        var count = 0;

        while (!ct.IsCancellationRequested)
        {
            var read = await reader.ReadAsync(buffer.AsMemory(), ct).ConfigureAwait(false);
            if (read == 0) break;

            var text = new string(buffer, 0, read);
            _bytesReceived?.Invoke(System.Text.Encoding.UTF8.GetByteCount(text));

            foreach (var frame in parser.Feed(text))
            {
                count++;

                if (frame.Kind == RtdbEventKind.AuthRevoked) throw new RtdbAuthRevokedException();

                onEvent(frame);
            }
        }

        return count;
    }

    // ---------------------------------------------------------------- request plumbing

    private async Task<HttpRequestMessage> CreateRequestAsync(
        HttpMethod method,
        string path,
        CancellationToken ct,
        string? accept = null)
    {
        var token = await _tokenProvider(ct).ConfigureAwait(false);
        if (string.IsNullOrEmpty(token)) throw new RtdbException("Sign in to your account first.");

        var request = new HttpRequestMessage(method, BuildUri(path, token));

        if (accept is not null) request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue(accept));
        request.Headers.UserAgent.ParseAdd("AppLock-Sync/1.0");

        return request;
    }

    private async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(s_requestTimeout);

        HttpResponseMessage response;
        try
        {
            response = await _http.SendAsync(request, timeout.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new RtdbException("The database did not answer in time.");
        }

        if (response.IsSuccessStatusCode) return response;

        var status = (int)response.StatusCode;
        response.Dispose();

        throw status switch
        {
            401 or 403 => new RtdbException(
                "Firebase refused the request. Sign in again, or check the database rules.", status),
            _ => new RtdbException($"The database answered with HTTP {status}.", status),
        };
    }

    private async Task SendWriteAsync(HttpMethod method, string path, object? value, CancellationToken ct)
    {
        using var response = await SendAuthorizedAsync(method, path, value, null, ct).ConfigureAwait(false);
    }

    /// <summary>
    /// Sends one authorized request. When Firebase rejects an ID token we still believed was valid
    /// (revoked session, early expiry, a clock that drifted) it asks for a fresh one and retries exactly
    /// once; a second rejection is reported rather than looped.
    /// </summary>
    private async Task<HttpResponseMessage> SendAuthorizedAsync(
        HttpMethod method,
        string path,
        object? value,
        string? accept,
        CancellationToken ct)
    {
        for (var attempt = 0; ; attempt++)
        {
            using var request = await CreateRequestAsync(method, path, ct, accept).ConfigureAwait(false);

            if (value is not null)
            {
                var json = JsonSerializer.Serialize(value);
                request.Content = new StringContent(json, System.Text.Encoding.UTF8, "application/json");
            }

            try
            {
                return await SendAsync(request, ct).ConfigureAwait(false);
            }
            catch (RtdbException ex) when (attempt == 0 && ex.StatusCode is 401 or 403 && _refreshToken is not null)
            {
                await RefreshTokenAsync(ct).ConfigureAwait(false);
            }
        }
    }

    /// <summary>
    /// Asks the auth service for a new token. A failure here is logged, not thrown: the caller still
    /// has the original rejection (or the reconnect loop its backoff) to decide what happens next.
    /// </summary>
    private async Task RefreshTokenAsync(CancellationToken ct)
    {
        if (_refreshToken is null) return;

        try
        {
            await _refreshToken(ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            // Shutting down.
        }
        catch (Exception ex)
        {
            _log?.Invoke($"token refresh: {ex.Message}");
        }
    }

    /// <summary>
    /// Builds <c>{base}/{path}.json?auth=token</c> while preserving the emulator's <c>ns</c> query.
    /// Path segments are escaped; separators are not.
    /// </summary>
    public Uri BuildUri(string path, string token)
    {
        var builder = new UriBuilder(_baseUri);
        var basePath = builder.Path.TrimEnd('/');
        var relative = path.Trim('/');

        var segments = relative
            .Split('/', StringSplitOptions.RemoveEmptyEntries)
            .Select(Uri.EscapeDataString);

        var joined = string.Join('/', segments);
        builder.Path = basePath + (joined.Length == 0 ? "/.json" : $"/{joined}.json");

        var query = builder.Query.TrimStart('?');
        var parts = query
            .Split('&', StringSplitOptions.RemoveEmptyEntries)
            .Where(part => !part.StartsWith("auth=", StringComparison.Ordinal))
            .ToList();

        parts.Add("auth=" + Uri.EscapeDataString(token));
        builder.Query = string.Join('&', parts);

        return builder.Uri;
    }

    public void Dispose()
    {
        if (_ownsHttpClient) _http.Dispose();
    }

    /// <summary>Signals that the stream token is no longer valid; the loop reconnects with a new one.</summary>
    private sealed class RtdbAuthRevokedException : Exception
    {
    }
}
