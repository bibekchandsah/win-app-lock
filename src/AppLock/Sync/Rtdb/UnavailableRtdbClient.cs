using System;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace AppLock.Sync.Rtdb;

/// <summary>
/// Stands in when no Firebase project is configured. Every call fails with the same clear message, so
/// the settings page can explain the problem instead of the app crashing on a missing URL.
/// </summary>
public sealed class UnavailableRtdbClient : IRtdbClient
{
    public const string Message = "Firebase is not configured. Add sync.config.json to connect this PC.";

    public Task<JsonElement?> GetAsync(string path, CancellationToken ct = default) => throw new RtdbException(Message);

    public Task PutAsync(string path, object? value, CancellationToken ct = default) => throw new RtdbException(Message);

    public Task PatchAsync(string path, object value, CancellationToken ct = default) => throw new RtdbException(Message);

    public Task DeleteAsync(string path, CancellationToken ct = default) => throw new RtdbException(Message);

    public Task WatchAsync(string path, Action<RtdbEvent> onEvent, CancellationToken ct = default) =>
        throw new RtdbException(Message);
}
