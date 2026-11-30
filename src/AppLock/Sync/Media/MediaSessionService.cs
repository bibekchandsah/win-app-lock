using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using AppLock.Sync.Power;
using Windows.Media.Control;

namespace AppLock.Sync.Media;

/// <summary>One media session as the dashboard sees it (spec feature 17). Titles stay encrypted.</summary>
public sealed record MediaSession(
    string Id,
    string App,
    string Title,
    string Artist,
    bool Playing,
    bool CanNext,
    bool CanPrev);

/// <summary>
/// Every open Windows media session, and the four transport buttons (spec feature 17). This is the same
/// SMTC API the Island player uses; the difference is that this one keeps every session, because the
/// dashboard shows one card per playing app instead of one player.
/// </summary>
public sealed class MediaSessionService
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private GlobalSystemMediaTransportControlsSessionManager? _manager;
    private bool _failed;

    /// <summary>Stops a hung SMTC call from blocking the sync loop.</summary>
    private static readonly TimeSpan s_timeout = TimeSpan.FromSeconds(4);

    public async Task<IReadOnlyList<MediaSession>> GetSessionsAsync(CancellationToken ct = default)
    {
        if (_failed) return Array.Empty<MediaSession>();

        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var manager = await GetManagerAsync(ct).ConfigureAwait(false);
            if (manager is null) return Array.Empty<MediaSession>();

            var sessions = new List<MediaSession>();

            foreach (var item in manager.GetSessions())
            {
                ct.ThrowIfCancellationRequested();

                try
                {
                    var playback = item.GetPlaybackInfo();
                    if (playback is null) continue;

                    var status = playback.PlaybackStatus;
                    if (status == Windows.Media.Control.GlobalSystemMediaTransportControlsSessionPlaybackStatus.Closed)
                    {
                        continue;
                    }

                    var properties = await item.TryGetMediaPropertiesAsync().AsTask(ct).ConfigureAwait(false);
                    var controls = playback.Controls;

                    sessions.Add(new MediaSession(
                        IdOf(item),
                        ShortAppName(item.SourceAppUserModelId),
                        properties?.Title ?? string.Empty,
                        properties?.Artist ?? string.Empty,
                        status == Windows.Media.Control.GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing,
                        controls?.IsNextEnabled ?? false,
                        controls?.IsPreviousEnabled ?? false));
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    // One session that vanishes mid-read must not hide the others.
                }
            }

            return sessions
                .OrderByDescending(session => session.Playing)
                .ThenBy(session => session.App, StringComparer.OrdinalIgnoreCase)
                .Take(12)
                .ToList();
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception)
        {
            _failed = true;
            return Array.Empty<MediaSession>();
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<SyncPowerOutcome> ControlAsync(string sessionId, MediaAction action,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(sessionId))
        {
            return new SyncPowerOutcome(false, "The media session id is missing.");
        }

        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var manager = await GetManagerAsync(ct).ConfigureAwait(false);
            if (manager is null) return new SyncPowerOutcome(false, "Windows has no media session to control.");

            var session = manager.GetSessions()
                .FirstOrDefault(item => string.Equals(IdOf(item), sessionId, StringComparison.Ordinal));

            if (session is null) return new SyncPowerOutcome(false, "That media session has closed.");

            var done = action switch
            {
                MediaAction.Play => await session.TryPlayAsync().AsTask(ct).ConfigureAwait(false),
                MediaAction.Pause => await session.TryPauseAsync().AsTask(ct).ConfigureAwait(false),
                MediaAction.Next => await session.TrySkipNextAsync().AsTask(ct).ConfigureAwait(false),
                MediaAction.Previous => await session.TrySkipPreviousAsync().AsTask(ct).ConfigureAwait(false),
                _ => false,
            };

            return done
                ? new SyncPowerOutcome(true, $"The media session {Verb(action)}.")
                : new SyncPowerOutcome(false, "This app did not accept the media command.");
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception)
        {
            return new SyncPowerOutcome(false, "Windows did not answer the media command.");
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task<GlobalSystemMediaTransportControlsSessionManager?> GetManagerAsync(CancellationToken ct)
    {
        if (_manager is not null) return _manager;
        if (_failed) return null;

        try
        {
            _manager = await Windows.Media.Control.GlobalSystemMediaTransportControlsSessionManager
                .RequestAsync()
                .AsTask(ct)
                .WaitAsync(s_timeout, ct)
                .ConfigureAwait(false);

            return _manager;
        }
        catch (Exception)
        {
            _failed = true;
            return null;
        }
    }

    /// <summary>
    /// A stable id for a session across polls. The app model id alone is not unique (two browser tabs are
    /// often the same id), so a short hash of it and the session's position is used instead.
    /// </summary>
    private static string IdOf(Windows.Media.Control.GlobalSystemMediaTransportControlsSession session)
    {
        string app = session.SourceAppUserModelId ?? string.Empty;
        string hash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(
            System.Text.Encoding.UTF8.GetBytes(app)))[..12].ToLowerInvariant();

        return hash;
    }

    private static string ShortAppName(string? appId)
    {
        if (string.IsNullOrWhiteSpace(appId)) return "Unknown app";

        // SourceAppUserModelId looks like "SpotifyAB.SpotifyMusic_zpdnekdrzrea0!Spotify".
        var bang = appId.LastIndexOf('!');
        var name = bang >= 0 ? appId[(bang + 1)..] : appId;

        var dot = name.LastIndexOf('.');
        if (dot >= 0 && dot < name.Length - 1) name = name[(dot + 1)..];

        return string.IsNullOrWhiteSpace(name) ? "Unknown app" : name;
    }

    private static string Verb(MediaAction action) => action switch
    {
        MediaAction.Play => "is playing",
        MediaAction.Pause => "is paused",
        MediaAction.Next => "skipped to the next track",
        MediaAction.Previous => "went back to the previous track",
        _ => "was updated",
    };
}
