using System;
using AppLock.Models;

namespace AppLock.Sync.Backend;

/// <summary>
/// Helpers for the optional AppLock backend (Vercel) that holds the private API keys.
/// When <c>backendUrl</c> is set in sync.config.json, the PC sends the IP lookups and the
/// GitHub upload calls there with its Firebase ID token, and no API key ships with the app.
/// </summary>
public static class SyncBackend
{
    /// <summary>The configured backend address without a trailing slash, or an empty string.</summary>
    public static string Trim(string? backendUrl) => (backendUrl ?? string.Empty).Trim().TrimEnd('/');

    /// <summary>True when the config holds an absolute HTTPS backend address.</summary>
    public static bool IsConfigured(SyncConfig? config) => IsConfigured(config?.BackendUrl);

    public static bool IsConfigured(string? backendUrl)
    {
        var value = Trim(backendUrl);
        return Uri.TryCreate(value, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps;
    }

    /// <summary>Makes the full URL of one backend route, for example https://host/api/ipinfo.</summary>
    public static Uri Endpoint(string backendUrl, string path) =>
        new($"{Trim(backendUrl)}/{path.TrimStart('/')}");
}
