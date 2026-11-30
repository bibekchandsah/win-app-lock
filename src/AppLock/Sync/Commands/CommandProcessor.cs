using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using AppLock.Models;
using AppLock.Sync.Crypto;
using AppLock.Sync.Rtdb;

namespace AppLock.Sync.Commands;

/// <summary>One command the PC finished handling, for the log and the Island card.</summary>
public sealed record SyncCommandCompleted(
    SyncCommand? Command,
    string Label,
    SyncCommandOutcome Outcome,
    bool SecurityEvent);

/// <summary>
/// The command pipeline from spec 9: receive → validate → local policy → proof/tier → rate limit →
/// execute → result → audit → Island card. Permissions are decided here, from this PC's protected
/// settings only; the cloud is never trusted for what a web session may do.
/// </summary>
public sealed class CommandProcessor : IAsyncDisposable
{
    public const int CloudAuditCapacity = 200;

    /// <summary>How long a sealed secret result stays readable on the web (spec feature 30).</summary>
    public static readonly TimeSpan SecretResultTtl = TimeSpan.FromSeconds(60);
    public const int ProcessedCapacity = 500;

    public static readonly TimeSpan ProcessedWindow = TimeSpan.FromHours(24);
    public static readonly TimeSpan StepUpWindow = TimeSpan.FromMinutes(5);

    private readonly IRtdbClient _rtdb;
    private readonly Func<SyncSettings> _settings;
    private readonly Action _persist;
    private readonly Func<byte[]?>? _commandKey;
    private readonly ServerClock _clock;
    private readonly IReadOnlyDictionary<string, ICommandExecutor> _executors;
    private readonly CommandRateLimiter _limiter;
    private readonly CommandAuditLog _audit;
    private readonly Action<string>? _log;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly Queue<string> _cloudAuditIds = new();

    private CancellationTokenSource? _cts;
    private Task? _loop;
    private string _uid = string.Empty;
    private string _deviceId = string.Empty;

    public CommandProcessor(
        IRtdbClient rtdb,
        Func<SyncSettings> settings,
        Action persist,
        Func<byte[]?>? commandKey,
        ServerClock clock,
        IReadOnlyDictionary<string, ICommandExecutor> executors,
        Action<string>? log = null,
        CommandRateLimiter? limiter = null,
        CommandAuditLog? audit = null)
    {
        _rtdb = rtdb ?? throw new ArgumentNullException(nameof(rtdb));
        _settings = settings ?? throw new ArgumentNullException(nameof(settings));
        _persist = persist ?? throw new ArgumentNullException(nameof(persist));
        _commandKey = commandKey;
        _clock = clock ?? throw new ArgumentNullException(nameof(clock));
        _executors = executors ?? throw new ArgumentNullException(nameof(executors));
        _limiter = limiter ?? new CommandRateLimiter();
        _audit = audit ?? new CommandAuditLog();
        _log = log;
    }

    public event EventHandler? StateChanged;

    public event EventHandler<SyncCommandCompleted>? CommandCompleted;

    public bool IsRunning => _loop is { IsCompleted: false };

    public string LastError { get; private set; } = string.Empty;

    /// <summary>How many commands this session handled, so the settings page can show activity.</summary>
    public int HandledCount { get; private set; }

    public CommandAuditLog Audit => _audit;

    public CommandRateLimiter Limiter => _limiter;

    public bool IsPaused => _settings().RemotePaused;

    /// <summary>Server time when it is known; the PC clock only as a last resort before the first sync.</summary>
    public DateTimeOffset Now => _clock.IsSynchronized ? _clock.UtcNow : DateTimeOffset.UtcNow;

    public static string CommandsPath(string uid, string deviceId) => $"users/{uid}/devices/{deviceId}/commands";

    public static string ResultsPath(string uid, string deviceId) => $"users/{uid}/devices/{deviceId}/results";

    public static string AuditPath(string uid, string deviceId) => $"users/{uid}/devices/{deviceId}/audit";

    // ---------------------------------------------------------------- lifecycle

    public void Start(string uid, string deviceId)
    {
        if (string.IsNullOrWhiteSpace(uid) || string.IsNullOrWhiteSpace(deviceId)) return;
        if (IsRunning && _uid == uid && _deviceId == deviceId) return;

        Stop();

        _uid = uid;
        _deviceId = deviceId;
        LastError = string.Empty;
        SyncCommandCatalog.EnsureDefaults(_settings());

        var cts = new CancellationTokenSource();
        _cts = cts;
        _loop = Task.Run(() => WatchAsync(cts.Token));

        RaiseStateChanged();
    }

    public void Stop()
    {
        var cts = _cts;
        if (cts is null) return;

        _cts = null;
        _loop = null;

        try
        {
            cts.Cancel();
        }
        catch (ObjectDisposedException)
        {
            // Already finished.
        }

        cts.Dispose();
        RaiseStateChanged();
    }

    public async ValueTask DisposeAsync()
    {
        var loop = _loop;
        Stop();

        if (loop is not null)
        {
            try
            {
                await loop.ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                // Normal shutdown.
            }
        }

        _gate.Dispose();
    }

    private async Task WatchAsync(CancellationToken ct)
    {
        var path = CommandsPath(_uid, _deviceId);

        try
        {
            await _rtdb.WatchAsync(path, frame => HandleFrame(frame), ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // Normal shutdown.
        }
        catch (Exception ex)
        {
            LastError = $"commands: {ex.Message}";
            _log?.Invoke(LastError);
            RaiseStateChanged();
        }
    }

    /// <summary>
    /// A stream frame can carry the whole commands node or one command. Both shapes are handled, and
    /// the work is queued so commands never run concurrently.
    /// </summary>
    private void HandleFrame(RtdbEvent frame)
    {
        if (frame.Kind is not (RtdbEventKind.Put or RtdbEventKind.Patch)) return;
        if (frame.Data is not { } data || data.ValueKind != JsonValueKind.Object) return;

        if (data.TryGetProperty("type", out _))
        {
            var cmdId = frame.Path.Trim('/').Split('/').LastOrDefault();
            if (!string.IsNullOrEmpty(cmdId)) Queue(cmdId!, data.Clone());
            return;
        }

        foreach (var child in data.EnumerateObject())
        {
            if (child.Value.ValueKind == JsonValueKind.Object && child.Value.TryGetProperty("type", out _))
            {
                Queue(child.Name, child.Value.Clone());
            }
        }
    }

    private void Queue(string cmdId, JsonElement node)
    {
        var ct = _cts?.Token ?? CancellationToken.None;

        _ = Task.Run(async () =>
        {
            try
            {
                await ProcessCommandAsync(cmdId, node, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                // Shutdown in the middle of a command; the node stays and is retried next start.
            }
            catch (Exception ex)
            {
                LastError = ex.Message;
                _log?.Invoke($"[Sync] command {cmdId}: {ex.Message}");
            }
        }, CancellationToken.None);
    }

    // ---------------------------------------------------------------- pipeline

    /// <summary>Runs one command node through the pipeline. Public so tests can drive it directly.</summary>
    public async Task ProcessCommandAsync(string cmdId, JsonElement node, CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await HandleCoreAsync(cmdId, node, ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task HandleCoreAsync(string cmdId, JsonElement node, CancellationToken ct)
    {
        var settings = _settings();

        if (!settings.RemoteControlEnabled)
        {
            await CompleteAsync(cmdId, null, SyncCommandStatus.Rejected,
                "Remote control is off on this PC.", securityEvent: false, ct).ConfigureAwait(false);
            return;
        }

        if (settings.RemotePaused)
        {
            await CompleteAsync(cmdId, null, SyncCommandStatus.Rejected,
                "Remote control is paused on this PC.", securityEvent: false, ct).ConfigureAwait(false);
            return;
        }

        if (!SyncCommandEnvelope.TryParse(cmdId, node, out var command, out var error) || command is null)
        {
            await CompleteAsync(cmdId, null, SyncCommandStatus.Rejected, error, securityEvent: false, ct)
                .ConfigureAwait(false);
            return;
        }

        var now = Now;
        var nowMs = now.ToUnixTimeMilliseconds();

        // A replay must not overwrite the original result or run twice; drop the node quietly.
        if (IsProcessed(settings, command.CmdId, nowMs))
        {
            await DeleteCommandAsync(cmdId, ct).ConfigureAwait(false);
            return;
        }

        if (!SyncCommandCatalog.TryGet(command.Type, out var definition) || definition is null)
        {
            await CompleteAsync(cmdId, command, SyncCommandStatus.Rejected,
                "This PC does not support that command.", securityEvent: false, ct).ConfigureAwait(false);
            return;
        }

        if (!SyncCommandCatalog.IsClassEnabled(settings, definition.ClassId))
        {
            await CompleteAsync(cmdId, command, SyncCommandStatus.Rejected,
                $"Remote {SyncCommandCatalog.ClassLabel(definition.ClassId)} commands are turned off on this PC.",
                securityEvent: false, ct).ConfigureAwait(false);
            return;
        }

        if (nowMs > command.ExpiresAt)
        {
            await CompleteAsync(cmdId, command, SyncCommandStatus.Expired,
                "This command expired before it arrived.", securityEvent: false, ct).ConfigureAwait(false);
            return;
        }

        if (command.CreatedAt > nowMs + SyncCommandEnvelope.MaxClockSkewMs)
        {
            await CompleteAsync(cmdId, command, SyncCommandStatus.Rejected,
                "The command timestamp is in the future; check this PC's clock.", securityEvent: false, ct)
                .ConfigureAwait(false);
            return;
        }

        if (command.ExpiresAt - command.CreatedAt > SyncCommandEnvelope.MaxLifetimeMs ||
            command.ExpiresAt <= command.CreatedAt)
        {
            await CompleteAsync(cmdId, command, SyncCommandStatus.Rejected,
                "A command may live for at most ten minutes.", securityEvent: false, ct).ConfigureAwait(false);
            return;
        }

        if (!_limiter.TryConsume(now))
        {
            await CompleteAsync(cmdId, command, SyncCommandStatus.Rejected,
                "Too many commands in the last minute; try again shortly.", securityEvent: false, ct)
                .ConfigureAwait(false);
            return;
        }

        var required = SyncCommandCatalog.EffectiveTier(settings, definition, command.Payload);
        if (command.Tier < required)
        {
            await CompleteAsync(cmdId, command, SyncCommandStatus.Rejected,
                $"This PC requires tier {required} for {SyncCommandCatalog.ClassLabel(definition.ClassId)} commands.",
                securityEvent: false, ct).ConfigureAwait(false);
            return;
        }

        if (required >= (int)SyncCommandTier.Proof)
        {
            if (EvaluateProof(command, required, now) is { } rejection)
            {
                await CompleteAsync(cmdId, command, SyncCommandStatus.Rejected, rejection.Message,
                    rejection.Security, ct).ConfigureAwait(false);
                return;
            }
        }

        if (!_executors.TryGetValue(definition.ClassId, out var executor) || executor is null)
        {
            await CompleteAsync(cmdId, command, SyncCommandStatus.Rejected,
                "This PC has no handler for that command.", securityEvent: false, ct).ConfigureAwait(false);
            return;
        }

        SyncCommandOutcome outcome;
        try
        {
            outcome = await executor.ExecuteAsync(command, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            return;
        }
        catch (Exception ex)
        {
            _log?.Invoke($"[Sync] {command.Type}: {ex.Message}");
            outcome = SyncCommandOutcome.Failed("The command failed on this PC.");
        }

        await CompleteAsync(cmdId, command, outcome.Status, outcome.Message, securityEvent: false, ct, outcome.Secret)
            .ConfigureAwait(false);
    }

    private (string Message, bool Security)? EvaluateProof(SyncCommand command, int required, DateTimeOffset now)
    {
        if (_limiter.IsLockedOut(now))
        {
            var minutes = Math.Max(1, (int)Math.Ceiling(_limiter.LockoutRemaining(now).TotalMinutes));
            return ($"Too many failed proofs. Proof-protected commands are blocked for {minutes} more minute(s).", true);
        }

        var key = _commandKey?.Invoke();
        if (key is null || key.Length != 32)
        {
            return ("Set the Sync passphrase on this PC before passphrase-protected commands can run.", false);
        }

        var input = new SyncCommandProofInput(
            _deviceId,
            command.CmdId,
            command.Type,
            command.Payload,
            command.ExpiresAt,
            command.Nonce,
            command.Tier,
            command.StepUpAt);

        if (!SyncCommandProof.Verify(key, input, command.Proof))
        {
            var locked = _limiter.RegisterFailedProof(now);
            return locked
                ? ("Too many failed command proofs. Proof-protected commands are blocked for 15 minutes.", true)
                : ("The command proof did not match this PC's Sync key.", false);
        }

        if (required < (int)SyncCommandTier.StepUp) return null;

        if (command.StepUpAt is not { } stepUpAt || stepUpAt > command.CreatedAt ||
            command.CreatedAt - stepUpAt > (long)StepUpWindow.TotalMilliseconds)
        {
            return ("This command needs the Sync passphrase entered again within the last five minutes.", false);
        }

        return null;
    }

    // ---------------------------------------------------------------- results, audit, replay

    private async Task CompleteAsync(
        string cmdId,
        SyncCommand? command,
        string status,
        string message,
        bool securityEvent,
        CancellationToken ct,
        SyncEnvelope? secret = null)
    {
        var now = Now;
        var nowMs = now.ToUnixTimeMilliseconds();
        var safeMessage = Trim(message, 400);
        var tier = Math.Clamp(command?.Tier ?? 1, 1, 3);
        var type = command?.Type ?? "unknown";
        var classId = command is not null && SyncCommandCatalog.TryGet(command.Type, out var definition) &&
                      definition is not null
            ? definition.ClassId
            : string.Empty;
        var session = command?.Session ?? string.Empty;

        var resultPath = $"{ResultsPath(_uid, _deviceId)}/{cmdId}";

        try
        {
            var node = new Dictionary<string, object>
            {
                ["status"] = status,
                ["message"] = safeMessage,
                ["at"] = nowMs,
            };

            // Only an end-to-end sealed secret rides along; the PC never writes a key in clear.
            if (secret is not null)
            {
                node["secret"] = new Dictionary<string, object>
                {
                    ["v"] = secret.V,
                    ["n"] = secret.N,
                    ["c"] = secret.C,
                };
            }

            await _rtdb.PutAsync(resultPath, node, ct).ConfigureAwait(false);

            if (secret is not null) ScheduleSecretDeletion(resultPath);
        }
        catch (Exception ex) when (ex is RtdbException or HttpRequestException or TaskCanceledException)
        {
            LastError = ex.Message;
            _log?.Invoke($"[Sync] result {cmdId}: {ex.Message}");
        }

        await DeleteCommandAsync(cmdId, ct).ConfigureAwait(false);

        if (command is not null) MarkProcessed(cmdId, nowMs);

        _audit.Add(new SyncCommandAuditEntry(
            cmdId, now, type, classId, tier, status, session, safeMessage, securityEvent));

        await WriteAuditAsync(cmdId, type, tier, status, session, nowMs, ct).ConfigureAwait(false);

        HandledCount++;
        CommandCompleted?.Invoke(this, new SyncCommandCompleted(
            command,
            command is null ? "Remote command" : SyncCommandCatalog.Label(command.Type),
            new SyncCommandOutcome(status, safeMessage),
            securityEvent));
        RaiseStateChanged();
    }

    /// <summary>
    /// A secret result lives for a minute, then the PC deletes the node itself, so nothing sensitive
    /// waits in the database (spec feature 30).
    /// </summary>
    private void ScheduleSecretDeletion(string resultPath)
    {
        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(SecretResultTtl).ConfigureAwait(false);
                await _rtdb.DeleteAsync(resultPath, CancellationToken.None).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is RtdbException or HttpRequestException or TaskCanceledException)
            {
                _log?.Invoke($"[Sync] secret result cleanup: {ex.Message}");
            }
        });
    }

    private async Task WriteAuditAsync(
        string id,
        string type,
        int tier,
        string status,
        string session,
        long at,
        CancellationToken ct)
    {
        try
        {
            var entry = new Dictionary<string, object>
            {
                ["type"] = Trim(type, 40),
                ["tier"] = Math.Clamp(tier, 1, 3),
                ["status"] = SyncCommandStatus.IsKnown(status) ? status : SyncCommandStatus.Rejected,
                ["at"] = at,
            };

            if (session.Length is > 0 and <= SyncCommandEnvelope.MaxSessionLength) entry["session"] = session;

            await _rtdb.PutAsync($"{AuditPath(_uid, _deviceId)}/{id}", entry, ct).ConfigureAwait(false);

            _cloudAuditIds.Enqueue(id);
            while (_cloudAuditIds.Count > CloudAuditCapacity)
            {
                var oldest = _cloudAuditIds.Dequeue();
                try
                {
                    await _rtdb.DeleteAsync($"{AuditPath(_uid, _deviceId)}/{oldest}", ct).ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is RtdbException or HttpRequestException or TaskCanceledException)
                {
                    // Pruning is best effort; the audit node is metadata only.
                }
            }
        }
        catch (Exception ex) when (ex is RtdbException or HttpRequestException or TaskCanceledException)
        {
            LastError = ex.Message;
            _log?.Invoke($"[Sync] audit {id}: {ex.Message}");
        }
    }

    private async Task DeleteCommandAsync(string cmdId, CancellationToken ct)
    {
        try
        {
            await _rtdb.DeleteAsync($"{CommandsPath(_uid, _deviceId)}/{cmdId}", ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is RtdbException or HttpRequestException or TaskCanceledException)
        {
            LastError = ex.Message;
        }
    }

    private bool IsProcessed(SyncSettings settings, string cmdId, long nowMs)
    {
        if (!settings.ProcessedCommandIds.TryGetValue(cmdId, out var seenAt)) return false;

        var cutoff = nowMs - (long)ProcessedWindow.TotalMilliseconds;
        return seenAt >= cutoff;
    }

    private void MarkProcessed(string cmdId, long nowMs)
    {
        var settings = _settings();
        var cutoff = nowMs - (long)ProcessedWindow.TotalMilliseconds;

        foreach (var stale in settings.ProcessedCommandIds.Where(pair => pair.Value < cutoff)
                     .Select(pair => pair.Key).ToList())
        {
            settings.ProcessedCommandIds.Remove(stale);
        }

        settings.ProcessedCommandIds[cmdId] = nowMs;

        while (settings.ProcessedCommandIds.Count > ProcessedCapacity)
        {
            var oldest = settings.ProcessedCommandIds.OrderBy(pair => pair.Value).First().Key;
            settings.ProcessedCommandIds.Remove(oldest);
        }

        try
        {
            _persist();
        }
        catch (Exception ex)
        {
            _log?.Invoke($"[Sync] could not save processed command ids: {ex.Message}");
        }
    }

    private static string Trim(string value, int max)
        => value.Length <= max ? value : value[..max];

    private void RaiseStateChanged() => StateChanged?.Invoke(this, EventArgs.Empty);
}
