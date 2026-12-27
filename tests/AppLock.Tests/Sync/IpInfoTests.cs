using System.Net;
using System.Text;
using System.Text.Json;
using AppLock.Models;
using AppLock.Sync.Devices;
using AppLock.Sync.Rtdb;

namespace AppLock.Tests.Sync;

public sealed class IpInfoTests
{
    private const string Uid = "uid-1";
    private const string DeviceId = "0123456789abcdef0123456789abcdef";

    [Fact]
    public void Parse_ReadsTheIpInfoAnswer()
    {
        var details = IpInfo.Parse("""
            {"ip":"49.36.10.20","city":"Mumbai","region":"Maharashtra","country":"IN",
             "loc":"19.0728,72.8826","org":"AS55836 Reliance Jio Infocomm Limited","postal":"400001",
             "timezone":"Asia/Kolkata","hostname":"none"}
            """);

        Assert.NotNull(details);
        Assert.Equal("49.36.10.20", details!.Ip);
        Assert.Equal("Mumbai", details.City);
        Assert.Equal("IN", details.Country);
        Assert.Equal("AS55836 Reliance Jio Infocomm Limited", details.Org);
        Assert.Equal("Asia/Kolkata", details.Timezone);

        // A missing field stays empty and an error body is not an IP answer.
        Assert.Equal(string.Empty, IpInfo.Parse("{\"ip\":\"1.2.3.4\"}")!.City);
        Assert.Null(IpInfo.Parse("{\"error\":{\"title\":\"Wrong token\"}}"));
        Assert.Null(IpInfo.Parse("not json"));
    }

    [Fact]
    public void ToRecord_HoldsTheIpFieldsAndAServerTimestamp()
    {
        var record = IpInfo.ToRecord(new IpDetails("1.2.3.4", "Mumbai", "Maharashtra", "IN",
            "19.0,72.8", "Jio", "Asia/Kolkata", "400001", ""));

        Assert.Equal("1.2.3.4", record["ip"]);
        Assert.Equal("Mumbai", record["city"]);
        Assert.Equal("Jio", record["org"]);
        Assert.False(record.ContainsKey("hostname"));
        var stamp = Assert.IsType<Dictionary<string, object>>(record["updatedAt"]);
        Assert.Equal("timestamp", stamp[".sv"]);
    }

    [Fact]
    public void Endpoint_SendsTheTokenInTheQuery()
    {
        Assert.Equal("https://ipinfo.io/json?token=abc123", IpInfo.Endpoint("abc123").ToString());
        Assert.Equal($"{Uid}/devices/{DeviceId}/ip", IpInfo.Path(Uid, DeviceId).Replace($"users/", string.Empty));
    }

    [Fact]
    public async Task RunOnce_PutsTheDetailsUnderTheDeviceIpNode()
    {
        var rtdb = new FakeRtdb();
        var handler = new FakeHttp("""
            {"ip":"49.36.10.20","city":"Mumbai","region":"Maharashtra","country":"IN",
             "loc":"19.0728,72.8826","org":"Jio","timezone":"Asia/Kolkata"}
            """);
        var service = new IpInfoService(() => new SyncConfig { IpInfoApiKey = "tok" }, new HttpClient(handler));

        Assert.True(await service.RunOnceAsync(rtdb, Uid, DeviceId));

        Assert.Contains("token=tok", handler.RequestedUri);
        var (path, value) = Assert.Single(rtdb.Writes);
        Assert.Equal($"users/{Uid}/devices/{DeviceId}/ip", path);
        var record = Assert.IsType<Dictionary<string, object>>(value);
        Assert.Equal("49.36.10.20", record["ip"]);
        Assert.Equal("Mumbai", record["city"]);
        Assert.Empty(service.LastError);
    }

    [Fact]
    public async Task RunOnce_DoesNothing_WhenNoKeyIsSet()
    {
        var rtdb = new FakeRtdb();
        var handler = new FakeHttp("{}");
        var service = new IpInfoService(() => new SyncConfig(), new HttpClient(handler));

        Assert.False(await service.RunOnceAsync(rtdb, Uid, DeviceId));
        Assert.Empty(rtdb.Writes);
        Assert.Equal(string.Empty, handler.RequestedUri);
    }

    [Fact]
    public async Task RunOnce_ReportsABadKey()
    {
        var rtdb = new FakeRtdb();
        var handler = new FakeHttp("{\"error\":{\"title\":\"Wrong token\"}}", HttpStatusCode.Unauthorized);
        var service = new IpInfoService(() => new SyncConfig { IpInfoApiKey = "bad" }, new HttpClient(handler));

        Assert.False(await service.RunOnceAsync(rtdb, Uid, DeviceId));
        Assert.Empty(rtdb.Writes);
        Assert.Contains("401", service.LastError);
    }

    private const string LocateJson = """
        {
          "ip": "27.34.111.208", "country": "Nepal", "country_code": "NP", "is_eu": false,
          "city": "Kathmandu", "continent": "Asia", "latitude": 27.70169, "longitude": 85.3206,
          "time_zone": "Asia/Kathmandu", "postal_code": null, "subdivision": "Bagmati Province",
          "currency_code": "NPR", "calling_code": "977", "is_anycast": false, "is_satellite": false,
          "asn": {"asn": "AS17501", "route": "27.34.0.0/17", "netname": "WLINK-NEPAL-AS-AP",
            "name": "WorldLink Communications", "country_code": "NP", "domain": "worldlink.com.np",
            "type": "isp", "rir": "APNIC"},
          "privacy": {"is_abuser": true, "is_anonymous": false, "is_bogon": false, "is_hosting": false,
            "is_icloud_relay": false, "is_proxy": false, "is_tor": false, "is_vpn": false},
          "company": {"name": "Dynamic allocation for Broadband Subscribers", "domain": "worldlink.com.np",
            "country_code": "NP", "type": "isp"},
          "abuse": {"address": "Jawalakhel, Lalitpur, Kathmandu, Nepal", "country_code": "NP",
            "email": "abuse@worldlink.com.np", "name": "ABUSE WLINKNP",
            "network": "27.34.111.0 - 27.34.111.255", "phone": "+000000000"}
        }
        """;

    [Fact]
    public void IpLocate_ParsesTheFullAnswer()
    {
        var details = IpLocate.Parse(LocateJson);

        Assert.NotNull(details);
        Assert.Equal("27.34.111.208", details!.Ip);
        Assert.Equal("Nepal", details.Country);
        Assert.Equal("NP", details.CountryCode);
        Assert.Equal("Kathmandu", details.City);
        Assert.Equal("Bagmati Province", details.Subdivision);
        Assert.Equal("", details.PostalCode);
        Assert.Equal(27.70169, details.Latitude);
        Assert.Equal(85.3206, details.Longitude);
        Assert.Equal("NPR", details.CurrencyCode);
        Assert.Equal("977", details.CallingCode);
        Assert.Equal("AS17501", details.Asn!.Asn);
        Assert.Equal("WLINK-NEPAL-AS-AP", details.Asn.Netname);
        Assert.Equal("APNIC", details.Asn.Rir);
        Assert.True(details.Privacy!.IsAbuser);
        Assert.False(details.Privacy.IsVpn);
        Assert.Equal("Dynamic allocation for Broadband Subscribers", details.Company!.Name);
        Assert.Equal("abuse@worldlink.com.np", details.Abuse!.Email);

        Assert.Null(IpLocate.Parse("{\"error\":\"bad key\"}"));
    }

    [Fact]
    public void IpLocate_RecordAndTextHoldTheDetails()
    {
        var details = IpLocate.Parse(LocateJson)!;
        var record = IpLocate.ToRecord(details);

        Assert.Equal("27.34.111.208", record["ip"]);
        Assert.Equal("Nepal", record["country"]);
        Assert.False(record.ContainsKey("postal_code"));
        Assert.Equal("timestamp", Assert.IsType<Dictionary<string, object>>(record["updatedAt"])[".sv"]);
        var asn = Assert.IsType<Dictionary<string, object>>(record["asn"]);
        Assert.Equal("WLINK-NEPAL-AS-AP", asn["netname"]);
        var privacy = Assert.IsType<Dictionary<string, object>>(record["privacy"]);
        Assert.Equal(true, privacy["is_abuser"]);
        Assert.Equal(false, privacy["is_vpn"]);
        Assert.Equal("abuse@worldlink.com.np", Assert.IsType<Dictionary<string, object>>(record["abuse"])["email"]);

        var text = IpLocate.Describe(details);
        Assert.Contains("IP address: 27.34.111.208", text);
        Assert.Contains("Country: Nepal (NP)", text);
        Assert.Contains("ASN: AS17501 (WorldLink Communications)", text);
        Assert.Contains("Abuser", text);
        Assert.Contains("abuse@worldlink.com.np", text);
    }

    [Fact]
    public void IpInfo_PlaceAndSummaryComeFromTheDetails()
    {
        var details = new IpDetails("27.34.111.208", "Kathmandu", "Bagmati Province", "NP",
            "27.7,85.3", "AS17501 WorldLink", "Asia/Kathmandu", "", "");

        Assert.Equal("Kathmandu", IpInfo.Place(details));
        // With no city the region is the place, then the country.
        Assert.Equal("Bagmati Province", IpInfo.Place(new IpDetails("1.2.3.4", "", "Bagmati Province", "NP", "", "", "", "", "")));
        Assert.Equal(string.Empty, IpInfo.Place(null));
        Assert.Equal("27.34.111.208 · Kathmandu, Bagmati Province, NP · AS17501 WorldLink", IpInfo.Summary(details));
        Assert.Contains("Place: Kathmandu, Bagmati Province, NP", IpInfo.Describe(details));
    }

    [Fact]
    public async Task RunLocate_PutsTheFullDetailsOnlyWhenAsked()
    {
        var rtdb = new FakeRtdb();
        var handler = new FakeHttp(LocateJson);
        var service = new IpInfoService(
            () => new SyncConfig { IpInfoApiKey = "info-tok", IplocateApiKey = "locate-tok" },
            new HttpClient(handler));

        // The periodic report does not call iplocate.io; only the request does.
        Assert.Empty(rtdb.Writes);
        Assert.True(await service.RunLocateAsync(rtdb, Uid, DeviceId));
        Assert.Equal("https://iplocate.io/api/lookup/?apikey=locate-tok", handler.RequestedUri);
        var write = rtdb.Writes.Single(entry => entry.Path.EndsWith("/ipDetails", StringComparison.Ordinal));
        Assert.Equal($"users/{Uid}/devices/{DeviceId}/ipDetails", write.Path);
        Assert.Equal("27.34.111.208", Assert.IsType<Dictionary<string, object>>(write.Value)["ip"]);
        Assert.Equal("Kathmandu", service.LatestLocateDetails!.City);
    }

    [Fact]
    public async Task RunLocate_SaysWhenTheKeyIsMissing()
    {
        var rtdb = new FakeRtdb();
        var handler = new FakeHttp(LocateJson);
        var service = new IpInfoService(() => new SyncConfig { IpInfoApiKey = "info-tok" }, new HttpClient(handler));

        Assert.False(await service.RunLocateAsync(rtdb, Uid, DeviceId));
        Assert.Empty(rtdb.Writes);
        Assert.Equal(string.Empty, handler.RequestedUri);
        Assert.Contains("iplocate.io", await service.LoadMoreDetailsTextAsync());
    }

    [Fact]
    public async Task RunOnce_UsesTheBackend_WithTheFirebaseToken()
    {
        var rtdb = new FakeRtdb();
        var handler = new FakeHttp("""
            {"ip":"49.36.10.20","city":"Mumbai","country":"IN"}
            """);
        var service = new IpInfoService(
            () => new SyncConfig { BackendUrl = "https://applock.example.vercel.app/" },
            new HttpClient(handler),
            tokenProvider: _ => Task.FromResult("id-token"));

        Assert.True(await service.RunOnceAsync(rtdb, Uid, DeviceId));
        Assert.Equal("https://applock.example.vercel.app/api/ipinfo", handler.RequestedUri);
        Assert.Equal("Bearer id-token", handler.Authorization);
        Assert.Single(rtdb.Writes);
    }

    [Fact]
    public async Task RunOnce_BackendNeedsASignIn()
    {
        var rtdb = new FakeRtdb();
        var handler = new FakeHttp("{}");
        var service = new IpInfoService(
            () => new SyncConfig { BackendUrl = "https://applock.example.vercel.app" },
            new HttpClient(handler),
            tokenProvider: _ => Task.FromResult(string.Empty));

        Assert.False(await service.RunOnceAsync(rtdb, Uid, DeviceId));
        Assert.Empty(rtdb.Writes);
        Assert.Equal(string.Empty, handler.RequestedUri);
        Assert.Contains("Sign in", await service.RefreshInfoTextAsync());
    }

    [Fact]
    public async Task RunLocate_UsesTheBackend_WhenSet()
    {
        var rtdb = new FakeRtdb();
        var handler = new FakeHttp(LocateJson);
        var service = new IpInfoService(
            () => new SyncConfig
            {
                BackendUrl = "https://applock.example.vercel.app",
                IpInfoApiKey = "info-tok",
                IplocateApiKey = "locate-tok",
            },
            new HttpClient(handler),
            tokenProvider: _ => Task.FromResult("id-token"));

        // The backend wins over the local keys, so the PC does not need them.
        Assert.True(await service.RunLocateAsync(rtdb, Uid, DeviceId));
        Assert.Equal("https://applock.example.vercel.app/api/iplocate", handler.RequestedUri);
        Assert.Equal("Bearer id-token", handler.Authorization);
    }

    private sealed class FakeHttp : HttpMessageHandler
    {
        private readonly string _body;
        private readonly HttpStatusCode _status;

        public FakeHttp(string body, HttpStatusCode status = HttpStatusCode.OK)
        {
            _body = body;
            _status = status;
        }

        public string RequestedUri { get; private set; } = string.Empty;

        public string Authorization { get; private set; } = string.Empty;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            RequestedUri = request.RequestUri?.ToString() ?? string.Empty;
            Authorization = request.Headers.Authorization?.ToString() ?? string.Empty;
            return Task.FromResult(new HttpResponseMessage(_status)
            {
                Content = new StringContent(_body, Encoding.UTF8, "application/json"),
            });
        }
    }

    private sealed class FakeRtdb : IRtdbClient
    {
        public List<(string Path, object? Value)> Writes { get; } = new();

        public Task<JsonElement?> GetAsync(string path, CancellationToken ct = default) => Task.FromResult<JsonElement?>(null);

        public Task PutAsync(string path, object? value, CancellationToken ct = default)
        {
            Writes.Add((path, value));
            return Task.CompletedTask;
        }

        public Task PatchAsync(string path, object value, CancellationToken ct = default) => Task.CompletedTask;

        public Task DeleteAsync(string path, CancellationToken ct = default) => Task.CompletedTask;

        public Task WatchAsync(string path, Action<RtdbEvent> onEvent, CancellationToken ct = default) => Task.CompletedTask;
    }
}
