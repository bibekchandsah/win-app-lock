using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using AppLock.Models;
using AppLock.Sync.Backend;
using AppLock.Sync.Rtdb;

namespace AppLock.Sync.Devices;

/// <summary>The short public IP details that ipinfo.io returns for this PC.</summary>
public sealed record IpDetails(
    string Ip,
    string City,
    string Region,
    string Country,
    string Loc,
    string Org,
    string Timezone,
    string Postal,
    string Hostname);

/// <summary>The network that owns the address, from iplocate.io.</summary>
public sealed record IpLocateAsn(
    string Asn,
    string Route,
    string Netname,
    string Name,
    string CountryCode,
    string Domain,
    string Type,
    string Rir);

/// <summary>The privacy flags that iplocate.io reports for the address.</summary>
public sealed record IpLocatePrivacy(
    bool IsAbuser,
    bool IsAnonymous,
    bool IsBogon,
    bool IsHosting,
    bool IsIcloudRelay,
    bool IsProxy,
    bool IsTor,
    bool IsVpn);

/// <summary>The company behind the address, from iplocate.io.</summary>
public sealed record IpLocateCompany(string Name, string Domain, string CountryCode, string Type);

/// <summary>The abuse contact that iplocate.io lists for the address.</summary>
public sealed record IpLocateAbuse(
    string Address,
    string CountryCode,
    string Email,
    string Name,
    string Network,
    string Phone);

/// <summary>The full IP details that iplocate.io returns; it costs one of the daily requests.</summary>
public sealed record IpLocateDetails(
    string Ip,
    string Country,
    string CountryCode,
    bool IsEu,
    string City,
    string Continent,
    double? Latitude,
    double? Longitude,
    string TimeZone,
    string PostalCode,
    string Subdivision,
    string CurrencyCode,
    string CallingCode,
    bool IsAnycast,
    bool IsSatellite,
    IpLocateAsn? Asn,
    IpLocatePrivacy? Privacy,
    IpLocateCompany? Company,
    IpLocateAbuse? Abuse);

/// <summary>
/// Reads the ipinfo.io JSON answer and builds the plain record the dashboard shows under
/// users/{uid}/devices/{deviceId}/ip. The IP details are not secret: they tell the owner where the
/// PC is connected, so they are stored in plain form like presence.
/// </summary>
public static class IpInfo
{
    public const string BaseUrl = "https://ipinfo.io/json";

    public static string Path(string uid, string deviceId) => $"users/{uid}/devices/{deviceId}/ip";

    public static string DetailsPath(string uid, string deviceId) => $"users/{uid}/devices/{deviceId}/ipDetails";

    public static string RequestPath(string uid, string deviceId) => $"users/{uid}/devices/{deviceId}/ipDetailsRequest";

    public static Uri Endpoint(string apiKey) => new($"{BaseUrl}?token={Uri.EscapeDataString(apiKey)}");

    public static IpDetails? Parse(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return null;

            var ip = ReadString(root, "ip");
            if (ip.Length == 0) return null;

            return new IpDetails(
                ip,
                ReadString(root, "city"),
                ReadString(root, "region"),
                ReadString(root, "country"),
                ReadString(root, "loc"),
                ReadString(root, "org"),
                ReadString(root, "timezone"),
                ReadString(root, "postal"),
                ReadString(root, "hostname"));
        }
        catch (JsonException)
        {
            return null;
        }
    }

    public static Dictionary<string, object> ToRecord(IpDetails details)
    {
        var record = new Dictionary<string, object>
        {
            ["ip"] = details.Ip,
            ["updatedAt"] = new Dictionary<string, object> { [".sv"] = "timestamp" },
        };

        Add(record, "city", details.City);
        Add(record, "region", details.Region);
        Add(record, "country", details.Country);
        Add(record, "loc", details.Loc);
        Add(record, "org", details.Org);
        Add(record, "timezone", details.Timezone);
        Add(record, "postal", details.Postal);
        Add(record, "hostname", details.Hostname);
        return record;
    }

    /// <summary>One line for the Sync page: "27.34.111.208 · Kathmandu, Bagmati Province, NP · WorldLink".</summary>
    public static string Summary(IpDetails details)
    {
        var place = string.Join(", ", new[] { details.City, details.Region, details.Country }
            .Where(part => !string.IsNullOrWhiteSpace(part)));
        return string.Join(" · ", new[] { details.Ip, place, details.Org }
            .Where(part => !string.IsNullOrWhiteSpace(part)));
    }

    /// <summary>The place name for the GitHub commit message, for example "Kathmandu".</summary>
    public static string Place(IpDetails? details)
    {
        if (details is null) return string.Empty;
        if (!string.IsNullOrWhiteSpace(details.City)) return CleanPlace(details.City);
        if (!string.IsNullOrWhiteSpace(details.Region)) return CleanPlace(details.Region);
        return CleanPlace(details.Country);
    }

    /// <summary>The readable block the Sync page Info button shows.</summary>
    public static string Describe(IpDetails details)
    {
        var lines = new List<string>
        {
            $"IP address: {details.Ip}",
            $"Place: {JoinPlace(details.City, details.Region, details.Country)}",
        };

        AddLine(lines, "Provider", details.Org);
        AddLine(lines, "Coordinates", details.Loc);
        AddLine(lines, "Time zone", details.Timezone);
        AddLine(lines, "Postal code", details.Postal);
        AddLine(lines, "Host name", details.Hostname);
        return string.Join(Environment.NewLine, lines);
    }

    internal static string JoinPlace(params string[] parts)
    {
        var kept = parts.Where(part => !string.IsNullOrWhiteSpace(part)).ToArray();
        return kept.Length == 0 ? "—" : string.Join(", ", kept);
    }

    internal static void AddLine(List<string> lines, string label, string value)
    {
        if (!string.IsNullOrWhiteSpace(value)) lines.Add($"{label}: {value.Trim()}");
    }

    private static string CleanPlace(string value) => value.Trim().Replace(',', ' ');

    internal static void Add(Dictionary<string, object> record, string name, string value)
    {
        if (!string.IsNullOrWhiteSpace(value)) record[name] = value.Trim();
    }

    internal static string ReadString(JsonElement root, string name) =>
        root.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? (value.GetString() ?? string.Empty).Trim()
            : string.Empty;

    internal static bool ReadBool(JsonElement root, string name) =>
        root.TryGetProperty(name, out var value) && value.ValueKind is JsonValueKind.True or JsonValueKind.False
        && value.GetBoolean();

    internal static double? ReadDouble(JsonElement root, string name) =>
        root.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number
        && value.TryGetDouble(out var number)
            ? number
            : null;

    internal static JsonElement? ReadObject(JsonElement root, string name) =>
        root.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Object
            ? value
            : null;
}

/// <summary>
/// Reads the full iplocate.io JSON answer and builds the plain record the dashboard shows under
/// users/{uid}/devices/{deviceId}/ipDetails. The keys match the iplocate.io answer so the web
/// parser stays simple.
/// </summary>
public static class IpLocate
{
    public const string BaseUrl = "https://iplocate.io/api/lookup/";

    public static Uri Endpoint(string apiKey) => new($"{BaseUrl}?apikey={Uri.EscapeDataString(apiKey)}");

    public static IpLocateDetails? Parse(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return null;

            var ip = IpInfo.ReadString(root, "ip");
            if (ip.Length == 0) return null;

            var asn = IpInfo.ReadObject(root, "asn") is { } asnNode
                ? new IpLocateAsn(
                    IpInfo.ReadString(asnNode, "asn"),
                    IpInfo.ReadString(asnNode, "route"),
                    IpInfo.ReadString(asnNode, "netname"),
                    IpInfo.ReadString(asnNode, "name"),
                    IpInfo.ReadString(asnNode, "country_code"),
                    IpInfo.ReadString(asnNode, "domain"),
                    IpInfo.ReadString(asnNode, "type"),
                    IpInfo.ReadString(asnNode, "rir"))
                : null;

            var privacyNode = IpInfo.ReadObject(root, "privacy");
            var privacy = privacyNode is { } p
                ? new IpLocatePrivacy(
                    IpInfo.ReadBool(p, "is_abuser"),
                    IpInfo.ReadBool(p, "is_anonymous"),
                    IpInfo.ReadBool(p, "is_bogon"),
                    IpInfo.ReadBool(p, "is_hosting"),
                    IpInfo.ReadBool(p, "is_icloud_relay"),
                    IpInfo.ReadBool(p, "is_proxy"),
                    IpInfo.ReadBool(p, "is_tor"),
                    IpInfo.ReadBool(p, "is_vpn"))
                : null;

            var company = IpInfo.ReadObject(root, "company") is { } c
                ? new IpLocateCompany(
                    IpInfo.ReadString(c, "name"),
                    IpInfo.ReadString(c, "domain"),
                    IpInfo.ReadString(c, "country_code"),
                    IpInfo.ReadString(c, "type"))
                : null;

            var abuse = IpInfo.ReadObject(root, "abuse") is { } a
                ? new IpLocateAbuse(
                    IpInfo.ReadString(a, "address"),
                    IpInfo.ReadString(a, "country_code"),
                    IpInfo.ReadString(a, "email"),
                    IpInfo.ReadString(a, "name"),
                    IpInfo.ReadString(a, "network"),
                    IpInfo.ReadString(a, "phone"))
                : null;

            return new IpLocateDetails(
                ip,
                IpInfo.ReadString(root, "country"),
                IpInfo.ReadString(root, "country_code"),
                IpInfo.ReadBool(root, "is_eu"),
                IpInfo.ReadString(root, "city"),
                IpInfo.ReadString(root, "continent"),
                IpInfo.ReadDouble(root, "latitude"),
                IpInfo.ReadDouble(root, "longitude"),
                IpInfo.ReadString(root, "time_zone"),
                IpInfo.ReadString(root, "postal_code"),
                IpInfo.ReadString(root, "subdivision"),
                IpInfo.ReadString(root, "currency_code"),
                IpInfo.ReadString(root, "calling_code"),
                IpInfo.ReadBool(root, "is_anycast"),
                IpInfo.ReadBool(root, "is_satellite"),
                asn,
                privacy,
                company,
                abuse);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    public static Dictionary<string, object> ToRecord(IpLocateDetails details)
    {
        var record = new Dictionary<string, object>
        {
            ["ip"] = details.Ip,
            ["updatedAt"] = new Dictionary<string, object> { [".sv"] = "timestamp" },
            ["is_eu"] = details.IsEu,
            ["is_anycast"] = details.IsAnycast,
            ["is_satellite"] = details.IsSatellite,
        };

        IpInfo.Add(record, "country", details.Country);
        IpInfo.Add(record, "country_code", details.CountryCode);
        IpInfo.Add(record, "city", details.City);
        IpInfo.Add(record, "continent", details.Continent);
        IpInfo.Add(record, "time_zone", details.TimeZone);
        IpInfo.Add(record, "postal_code", details.PostalCode);
        IpInfo.Add(record, "subdivision", details.Subdivision);
        IpInfo.Add(record, "currency_code", details.CurrencyCode);
        IpInfo.Add(record, "calling_code", details.CallingCode);
        if (details.Latitude is { } latitude) record["latitude"] = latitude;
        if (details.Longitude is { } longitude) record["longitude"] = longitude;

        if (details.Asn is { } asn)
        {
            var node = new Dictionary<string, object>();
            IpInfo.Add(node, "asn", asn.Asn);
            IpInfo.Add(node, "route", asn.Route);
            IpInfo.Add(node, "netname", asn.Netname);
            IpInfo.Add(node, "name", asn.Name);
            IpInfo.Add(node, "country_code", asn.CountryCode);
            IpInfo.Add(node, "domain", asn.Domain);
            IpInfo.Add(node, "type", asn.Type);
            IpInfo.Add(node, "rir", asn.Rir);
            if (node.Count > 0) record["asn"] = node;
        }

        if (details.Privacy is { } privacy)
        {
            record["privacy"] = new Dictionary<string, object>
            {
                ["is_abuser"] = privacy.IsAbuser,
                ["is_anonymous"] = privacy.IsAnonymous,
                ["is_bogon"] = privacy.IsBogon,
                ["is_hosting"] = privacy.IsHosting,
                ["is_icloud_relay"] = privacy.IsIcloudRelay,
                ["is_proxy"] = privacy.IsProxy,
                ["is_tor"] = privacy.IsTor,
                ["is_vpn"] = privacy.IsVpn,
            };
        }

        if (details.Company is { } company)
        {
            var node = new Dictionary<string, object>();
            IpInfo.Add(node, "name", company.Name);
            IpInfo.Add(node, "domain", company.Domain);
            IpInfo.Add(node, "country_code", company.CountryCode);
            IpInfo.Add(node, "type", company.Type);
            if (node.Count > 0) record["company"] = node;
        }

        if (details.Abuse is { } abuse)
        {
            var node = new Dictionary<string, object>();
            IpInfo.Add(node, "address", abuse.Address);
            IpInfo.Add(node, "country_code", abuse.CountryCode);
            IpInfo.Add(node, "email", abuse.Email);
            IpInfo.Add(node, "name", abuse.Name);
            IpInfo.Add(node, "network", abuse.Network);
            IpInfo.Add(node, "phone", abuse.Phone);
            if (node.Count > 0) record["abuse"] = node;
        }

        return record;
    }

    /// <summary>The readable block the Sync page and the dashboard show for the full details.</summary>
    public static string Describe(IpLocateDetails details)
    {
        var lines = new List<string> { "General" };
        IpInfo.AddLine(lines, "IP address", details.Ip);
        IpInfo.AddLine(lines, "Country", JoinName(details.Country, details.CountryCode));
        IpInfo.AddLine(lines, "Place", IpInfo.JoinPlace(details.City, details.Subdivision, details.Continent));
        IpInfo.AddLine(lines, "Coordinates", Coordinates(details.Latitude, details.Longitude));
        IpInfo.AddLine(lines, "Time zone", details.TimeZone);
        IpInfo.AddLine(lines, "Postal code", details.PostalCode);
        IpInfo.AddLine(lines, "Currency", details.CurrencyCode);
        IpInfo.AddLine(lines, "Calling code", details.CallingCode);
        lines.Add($"EU member: {YesNo(details.IsEu)} · Anycast: {YesNo(details.IsAnycast)} · Satellite: {YesNo(details.IsSatellite)}");

        if (details.Asn is { } asn)
        {
            lines.Add(string.Empty);
            lines.Add("Network (ASN)");
            IpInfo.AddLine(lines, "ASN", JoinName(asn.Asn, asn.Name));
            IpInfo.AddLine(lines, "Network name", asn.Netname);
            IpInfo.AddLine(lines, "Route", asn.Route);
            IpInfo.AddLine(lines, "Type", asn.Type);
            IpInfo.AddLine(lines, "Registrar (RIR)", asn.Rir);
            IpInfo.AddLine(lines, "Domain", asn.Domain);
            IpInfo.AddLine(lines, "Country", asn.CountryCode);
        }

        if (details.Company is { } company)
        {
            lines.Add(string.Empty);
            lines.Add("Company");
            IpInfo.AddLine(lines, "Name", company.Name);
            IpInfo.AddLine(lines, "Type", company.Type);
            IpInfo.AddLine(lines, "Domain", company.Domain);
            IpInfo.AddLine(lines, "Country", company.CountryCode);
        }

        if (details.Privacy is { } privacy)
        {
            lines.Add(string.Empty);
            lines.Add("Privacy");
            lines.Add(string.Join(" · ", new[]
            {
                Flag("Abuser", privacy.IsAbuser),
                Flag("Anonymous", privacy.IsAnonymous),
                Flag("Bogon", privacy.IsBogon),
                Flag("Hosting", privacy.IsHosting),
                Flag("iCloud relay", privacy.IsIcloudRelay),
                Flag("Proxy", privacy.IsProxy),
                Flag("Tor", privacy.IsTor),
                Flag("VPN", privacy.IsVpn),
            }));
        }

        if (details.Abuse is { } abuse)
        {
            lines.Add(string.Empty);
            lines.Add("Abuse contact");
            IpInfo.AddLine(lines, "Name", abuse.Name);
            IpInfo.AddLine(lines, "Email", abuse.Email);
            IpInfo.AddLine(lines, "Phone", abuse.Phone);
            IpInfo.AddLine(lines, "Address", abuse.Address);
            IpInfo.AddLine(lines, "Network", abuse.Network);
            IpInfo.AddLine(lines, "Country", abuse.CountryCode);
        }

        return string.Join(Environment.NewLine, lines);
    }

    private static string JoinName(string name, string code) =>
        string.IsNullOrWhiteSpace(code) ? name : string.IsNullOrWhiteSpace(name) ? code : $"{name} ({code})";

    private static string Coordinates(double? latitude, double? longitude) =>
        latitude is { } lat && longitude is { } lon
            ? string.Create(CultureInfo.InvariantCulture, $"{lat:0.#####}, {lon:0.#####}")
            : string.Empty;

    private static string YesNo(bool value) => value ? "yes" : "no";

    private static string Flag(string label, bool value) => $"{label}: {YesNo(value)}";
}

/// <summary>
/// Asks ipinfo.io for this PC's public IP details and writes them to the device node, so the web
/// dashboard can show where the PC is. It uses the backend in sync.config.json (backendUrl) when
/// set, otherwise a local ipinfoAPI key. It runs only while this PC is signed in and linked, asks
/// again every 30 minutes, and does nothing when neither is set.
/// The full iplocate.io details are fetched only on request: from the Sync page button, or when the
/// dashboard writes users/{uid}/devices/{deviceId}/ipDetailsRequest, so the daily limit is kept.
/// </summary>
public sealed class IpInfoService : IAsyncDisposable
{
    public static readonly TimeSpan DefaultInterval = TimeSpan.FromMinutes(30);

    private readonly Func<SyncConfig> _configProvider;
    private readonly Func<CancellationToken, Task<string>>? _tokenProvider;
    private readonly HttpClient _http;
    private readonly TimeSpan _interval;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly object _requestLock = new();

    private CancellationTokenSource? _cts;
    private Task? _loop;
    private Task? _watch;
    private IRtdbClient? _rtdb;
    private string _uid = string.Empty;
    private string _deviceId = string.Empty;
    private long _lastRequestAt;

    public string LastError { get; private set; } = string.Empty;

    public DateTimeOffset? LastSuccessUtc { get; private set; }

    /// <summary>The newest ipinfo.io answer, kept in memory for the Sync page and the commit message.</summary>
    public IpDetails? LatestDetails { get; private set; }

    /// <summary>The newest iplocate.io answer, kept in memory for the Sync page.</summary>
    public IpLocateDetails? LatestLocateDetails { get; private set; }

    /// <summary>The place name for the GitHub commit message, for example "Kathmandu".</summary>
    public string Place => IpInfo.Place(LatestDetails);

    /// <summary>One line about the last ipinfo.io answer, or an empty string before the first one.</summary>
    public string SummaryText => LatestDetails is { } details ? IpInfo.Summary(details) : string.Empty;

    /// <summary>True when the service holds a linked PC connection.</summary>
    public bool IsLinked => _rtdb is not null && _uid.Length > 0 && _deviceId.Length > 0;

    public bool IsRunning => _loop is { IsCompleted: false };

    public IpInfoService(
        Func<SyncConfig> configProvider,
        HttpClient? http = null,
        TimeSpan? interval = null,
        Func<CancellationToken, Task<string>>? tokenProvider = null)
    {
        _configProvider = configProvider ?? throw new ArgumentNullException(nameof(configProvider));
        _tokenProvider = tokenProvider;
        _http = http ?? new HttpClient { Timeout = TimeSpan.FromSeconds(20) };
        _interval = interval ?? DefaultInterval;
    }

    /// <summary>Starts the ipinfo.io loop and the dashboard request watch for one linked PC.</summary>
    public void Start(IRtdbClient rtdb, string uid, string deviceId)
    {
        if (rtdb is null || string.IsNullOrWhiteSpace(uid) || string.IsNullOrWhiteSpace(deviceId)) return;
        if (IsRunning && uid == _uid && deviceId == _deviceId) return;

        Stop();
        _rtdb = rtdb;
        _uid = uid;
        _deviceId = deviceId;
        _cts = new CancellationTokenSource();
        var token = _cts.Token;

        _loop = Task.Run(() => LoopAsync(rtdb, uid, deviceId, token), token);
        _watch = Task.Run(() => WatchRequestsAsync(rtdb, uid, deviceId, token), token);
    }

    public void Stop()
    {
        try { _cts?.Cancel(); } catch { }
        _cts?.Dispose();
        _cts = null;
        _loop = null;
        _watch = null;
        _rtdb = null;
        _uid = string.Empty;
        _deviceId = string.Empty;
    }

    public ValueTask DisposeAsync()
    {
        Stop();
        return ValueTask.CompletedTask;
    }

    private async Task LoopAsync(IRtdbClient rtdb, string uid, string deviceId, CancellationToken token)
    {
        while (!token.IsCancellationRequested)
        {
            try
            {
                await RunOnceAsync(rtdb, uid, deviceId, token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (Exception ex)
            {
                LastError = ex.Message;
                Debug.WriteLine($"[Sync] IP details failed: {ex.Message}");
            }

            try
            {
                await Task.Delay(_interval, token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }
    }

    /// <summary>
    /// Watches the request node the dashboard writes when the user presses "More details". One
    /// request is answered with one iplocate.io lookup, then the request node is removed.
    /// </summary>
    private async Task WatchRequestsAsync(IRtdbClient rtdb, string uid, string deviceId, CancellationToken token)
    {
        while (!token.IsCancellationRequested)
        {
            try
            {
                await rtdb.WatchAsync(
                    IpInfo.RequestPath(uid, deviceId),
                    evt => OnDetailsRequest(rtdb, uid, deviceId, evt),
                    token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[Sync] IP details request watch failed: {ex.Message}");
            }

            try
            {
                await Task.Delay(TimeSpan.FromSeconds(30), token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }
    }

    private void OnDetailsRequest(IRtdbClient rtdb, string uid, string deviceId, RtdbEvent evt)
    {
        if (evt.Kind is not (RtdbEventKind.Put or RtdbEventKind.Patch)) return;
        if (evt.Data is not { ValueKind: JsonValueKind.Object } data) return;
        if (!data.TryGetProperty("at", out var atValue) || !atValue.TryGetInt64(out var at) || at <= 0) return;

        lock (_requestLock)
        {
            if (at <= _lastRequestAt) return;
            _lastRequestAt = at;
        }

        _ = Task.Run(async () =>
        {
            try
            {
                await RunLocateAsync(rtdb, uid, deviceId).ConfigureAwait(false);
            }
            finally
            {
                try
                {
                    await rtdb.DeleteAsync(IpInfo.RequestPath(uid, deviceId)).ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    Debug.WriteLine($"[Sync] IP details request cleanup failed: {ex.Message}");
                }
            }
        });
    }

    /// <summary>
    /// One ipinfo.io lookup and one database write to the ip node. Returns true when the device
    /// node holds the new details. With no ipinfo.io key it does nothing and returns false.
    /// </summary>
    public async Task<bool> RunOnceAsync(IRtdbClient rtdb, string uid, string deviceId, CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var details = await FetchInfoAsync(ct).ConfigureAwait(false);
            if (details is null) return false;

            await rtdb.PutAsync(IpInfo.Path(uid, deviceId), IpInfo.ToRecord(details), ct).ConfigureAwait(false);
            LastError = string.Empty;
            LastSuccessUtc = DateTimeOffset.UtcNow;
            return true;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            LastError = ex.Message;
            Debug.WriteLine($"[Sync] IP details failed: {ex.Message}");
            return false;
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>
    /// One iplocate.io lookup and one database write to the ipDetails node. The caller decides when
    /// this runs, because the free key allows 1000 lookups a day.
    /// </summary>
    public async Task<bool> RunLocateAsync(IRtdbClient rtdb, string uid, string deviceId, CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var details = await FetchLocateAsync(ct).ConfigureAwait(false);
            if (details is null) return false;

            await rtdb.PutAsync(IpInfo.DetailsPath(uid, deviceId), IpLocate.ToRecord(details), ct).ConfigureAwait(false);
            LastError = string.Empty;
            LastSuccessUtc = DateTimeOffset.UtcNow;
            return true;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            LastError = ex.Message;
            Debug.WriteLine($"[Sync] IP locate failed: {ex.Message}");
            return false;
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>
    /// Sync page Info button: reads ipinfo.io again and returns the readable block. It also sends
    /// the details to the dashboard when this PC is linked.
    /// </summary>
    public async Task<string> RefreshInfoTextAsync(CancellationToken ct = default)
    {
        if (!HasInfoAccess(_configProvider()))
        {
            return "No ipinfo.io access. Add backendUrl or ipinfoAPI to sync.config.json.";
        }

        if (IsLinked && _rtdb is { } rtdb)
        {
            await RunOnceAsync(rtdb, _uid, _deviceId, ct).ConfigureAwait(false);
            if (LatestDetails is { } linked) return IpInfo.Describe(linked);
            return string.IsNullOrEmpty(LastError) ? "ipinfo.io did not answer." : LastError;
        }

        var details = await FetchInfoAsync(ct).ConfigureAwait(false);
        return details is { } found ? IpInfo.Describe(found) : LastError;
    }

    /// <summary>
    /// Sync page "More details" button: one iplocate.io lookup and the full readable block. It also
    /// sends the details to the dashboard when this PC is linked.
    /// </summary>
    public async Task<string> LoadMoreDetailsTextAsync(CancellationToken ct = default)
    {
        if (!HasLocateAccess(_configProvider()))
        {
            return "No iplocate.io access. Add backendUrl or iplocateAPI to sync.config.json.";
        }

        if (IsLinked && _rtdb is { } rtdb)
        {
            await RunLocateAsync(rtdb, _uid, _deviceId, ct).ConfigureAwait(false);
            if (LatestLocateDetails is { } linked) return IpLocate.Describe(linked);
            return string.IsNullOrEmpty(LastError) ? "iplocate.io did not answer." : LastError;
        }

        var details = await FetchLocateAsync(ct).ConfigureAwait(false);
        return details is { } found ? IpLocate.Describe(found) : LastError;
    }

    private static bool HasInfoAccess(SyncConfig? config) =>
        SyncBackend.IsConfigured(config) || !string.IsNullOrWhiteSpace(config?.IpInfoApiKey);

    private static bool HasLocateAccess(SyncConfig? config) =>
        SyncBackend.IsConfigured(config) || !string.IsNullOrWhiteSpace(config?.IplocateApiKey);

    /// <summary>The Firebase ID token for the backend, or an empty string when signed out.</summary>
    private async Task<string> GetTokenAsync(CancellationToken ct)
    {
        if (_tokenProvider is null) return string.Empty;

        try
        {
            return ((await _tokenProvider(ct).ConfigureAwait(false)) ?? string.Empty).Trim();
        }
        catch
        {
            return string.Empty;
        }
    }

    /// <summary>
    /// Builds the request for ipinfo.io: the backend route when backendUrl is set, otherwise the
    /// direct ipinfo.io URL with the local key. Returns null when nothing is configured.
    /// </summary>
    private async Task<HttpRequestMessage?> BuildInfoRequestAsync(CancellationToken ct)
    {
        var config = _configProvider();
        if (SyncBackend.IsConfigured(config))
        {
            var token = await GetTokenAsync(ct).ConfigureAwait(false);
            if (token.Length == 0) return null;

            var request = new HttpRequestMessage(HttpMethod.Get, SyncBackend.Endpoint(config!.BackendUrl, "api/ipinfo"));
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            return request;
        }

        var key = (config?.IpInfoApiKey ?? string.Empty).Trim();
        return key.Length == 0 ? null : new HttpRequestMessage(HttpMethod.Get, IpInfo.Endpoint(key));
    }

    private async Task<IpDetails?> FetchInfoAsync(CancellationToken ct)
    {
        using var request = await BuildInfoRequestAsync(ct).ConfigureAwait(false);
        if (request is null)
        {
            LastError = SyncBackend.IsConfigured(_configProvider())
                ? "Sign in to load the IP details."
                : string.Empty;
            return null;
        }

        using var response = await _http.SendAsync(request, ct).ConfigureAwait(false);
        var body = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
        {
            LastError = $"ipinfo.io answered HTTP {(int)response.StatusCode}.";
            return null;
        }

        var details = IpInfo.Parse(body);
        if (details is null)
        {
            LastError = "ipinfo.io did not return an IP address.";
            return null;
        }

        LatestDetails = details;
        return details;
    }

    /// <summary>
    /// Builds the request for iplocate.io: the backend route when backendUrl is set, otherwise the
    /// direct iplocate.io URL with the local key.
    /// </summary>
    private async Task<HttpRequestMessage?> BuildLocateRequestAsync(CancellationToken ct)
    {
        var config = _configProvider();
        if (SyncBackend.IsConfigured(config))
        {
            var token = await GetTokenAsync(ct).ConfigureAwait(false);
            if (token.Length == 0) return null;

            var request = new HttpRequestMessage(HttpMethod.Get, SyncBackend.Endpoint(config!.BackendUrl, "api/iplocate"));
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            return request;
        }

        var key = (config?.IplocateApiKey ?? string.Empty).Trim();
        return key.Length == 0 ? null : new HttpRequestMessage(HttpMethod.Get, IpLocate.Endpoint(key));
    }

    private async Task<IpLocateDetails?> FetchLocateAsync(CancellationToken ct)
    {
        using var request = await BuildLocateRequestAsync(ct).ConfigureAwait(false);
        if (request is null)
        {
            LastError = SyncBackend.IsConfigured(_configProvider())
                ? "Sign in to load the IP details."
                : "No iplocate.io key in sync.config.json.";
            return null;
        }

        using var response = await _http.SendAsync(request, ct).ConfigureAwait(false);
        var body = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
        {
            LastError = $"iplocate.io answered HTTP {(int)response.StatusCode}.";
            return null;
        }

        var details = IpLocate.Parse(body);
        if (details is null)
        {
            LastError = "iplocate.io did not return an IP address.";
            return null;
        }

        LatestLocateDetails = details;
        return details;
    }
}
