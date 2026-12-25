// SPDX-License-Identifier: GPL-3.0-or-later

using System.Net;
using System.Text.Json;
using MaxMind.GeoIP2;
using SourcePluginStats.Models;
using SourcePluginStats.Storage;

namespace SourcePluginStats.GeoIp;

/// <summary>
/// Resolves country and city locations exclusively for matched plugin servers:
///   1. Local SQLite cache (valid for 30 days)
///   2. Local MaxMind / DB-IP .mmdb database (if auto-detected or provided via -geoip)
///   3. Optional keyless HTTPS fallback via ipwho.is (cached in SQLite)
/// </summary>
public sealed class GeoIpResolver : IDisposable
{
    private readonly StatsDatabase _database;
    private readonly bool _useApiFallback;
    private readonly DatabaseReader? _mmdbReader;
    private readonly bool _mmdbSupportsCity;
    private readonly HttpClient _httpClient;
    private int _externalApiCallsInSession;
    private const int MaxExternalApiCallsPerRun = 150;

    public string ActiveModeDescription { get; }

    public GeoIpResolver(StatsDatabase database, string? explicitMmdbPath, bool useApiFallback)
    {
        _database = database;
        _useApiFallback = useApiFallback;
        _httpClient = new HttpClient { Timeout = TimeSpan.FromSeconds(5) };
        _httpClient.DefaultRequestHeaders.UserAgent.ParseAdd("SourcePluginStats/1.0");

        string? resolvedMmdb = ResolveMmdbPath(explicitMmdbPath);
        if (resolvedMmdb is not null)
        {
            _mmdbReader = new DatabaseReader(resolvedMmdb);
            _mmdbSupportsCity = _mmdbReader.Metadata.DatabaseType
                .Contains("City", StringComparison.OrdinalIgnoreCase);
            ActiveModeDescription = $"MaxMind MMDB ({Path.GetFileName(resolvedMmdb)}) + SQLite Cache";
        }
        else if (_useApiFallback)
        {
            ActiveModeDescription = "SQLite Cache + HTTPS Fallback (ipwho.is)";
        }
        else
        {
            ActiveModeDescription = "SQLite Cache only (no .mmdb found, API fallback disabled)";
        }
    }

    public async Task<GeoLocationInfo> ResolveAsync(string ipString, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(ipString) || !IPAddress.TryParse(ipString, out IPAddress? ipAddress))
            return GeoLocationInfo.Unknown;

        if (IsPrivateOrReserved(ipAddress))
            return new GeoLocationInfo("SDR", "Valve SDR / Private Network", string.Empty, "local");

        string canonicalIp = ipAddress.ToString();

        if (_database.TryGetCachedGeoIp(canonicalIp, maxAgeDays: 30, out GeoLocationInfo? cached) && cached is not null)
            return cached;

        if (_mmdbReader is not null)
        {
            GeoLocationInfo fromMmdb = LookupMmdb(ipAddress);
            if (fromMmdb.CountryCode != "??")
            {
                _database.UpsertCachedGeoIp(canonicalIp, fromMmdb);
                return fromMmdb;
            }
        }

        if (_useApiFallback && _externalApiCallsInSession < MaxExternalApiCallsPerRun)
        {
            if (_externalApiCallsInSession > 0)
                await Task.Delay(150, cancellationToken);

            _externalApiCallsInSession++;
            GeoLocationInfo? fromApi = await LookupIpWhoIsAsync(canonicalIp, cancellationToken);
            if (fromApi is not null && fromApi.CountryCode != "??")
            {
                _database.UpsertCachedGeoIp(canonicalIp, fromApi);
                return fromApi;
            }
        }

        return GeoLocationInfo.Unknown;
    }

    public static (string Ip, int Port) SplitEndpoint(string endpoint)
    {
        string trimmed = endpoint.Trim();

        if (trimmed.StartsWith('['))
        {
            int closeBracket = trimmed.IndexOf(']');
            if (closeBracket > 1)
            {
                string ipv6 = trimmed[1..closeBracket];
                int port = 0;
                if (closeBracket + 2 <= trimmed.Length && trimmed[closeBracket + 1] == ':')
                    int.TryParse(trimmed[(closeBracket + 2)..], out port);
                return (ipv6, port);
            }
        }

        int lastColon = trimmed.LastIndexOf(':');
        if (lastColon > 0 && int.TryParse(trimmed[(lastColon + 1)..], out int parsedPort))
            return (trimmed[..lastColon], parsedPort);

        return (trimmed, 0);
    }

    private GeoLocationInfo LookupMmdb(IPAddress ipAddress)
    {
        try
        {
            if (_mmdbReader is null)
                return GeoLocationInfo.Unknown;

            if (_mmdbSupportsCity)
            {
                if (_mmdbReader.TryCity(ipAddress, out var cityResp) && cityResp is not null)
                {
                    return new GeoLocationInfo(
                        cityResp.Country?.IsoCode ?? "??",
                        cityResp.Country?.Name ?? "Unknown",
                        cityResp.City?.Name ?? string.Empty,
                        "mmdb-city");
                }
            }
            else if (_mmdbReader.TryCountry(ipAddress, out var countryResp) && countryResp is not null)
            {
                return new GeoLocationInfo(
                    countryResp.Country?.IsoCode ?? "??",
                    countryResp.Country?.Name ?? "Unknown",
                    string.Empty,
                    "mmdb-country");
            }
        }
        catch
        {
            // Address not present in MMDB
        }

        return GeoLocationInfo.Unknown;
    }

    private async Task<GeoLocationInfo?> LookupIpWhoIsAsync(string ip, CancellationToken ct)
    {
        try
        {
            using HttpResponseMessage response = await _httpClient.GetAsync($"https://ipwho.is/{Uri.EscapeDataString(ip)}", ct);
            if (!response.IsSuccessStatusCode)
                return null;

            await using Stream body = await response.Content.ReadAsStreamAsync(ct);
            using JsonDocument doc = await JsonDocument.ParseAsync(body, cancellationToken: ct);
            JsonElement root = doc.RootElement;

            if (root.TryGetProperty("success", out JsonElement successProp) &&
                successProp.ValueKind == JsonValueKind.False)
            {
                return null;
            }

            string code = root.TryGetProperty("country_code", out JsonElement cc) && cc.ValueKind == JsonValueKind.String
                ? cc.GetString() ?? "??"
                : "??";
            string country = root.TryGetProperty("country", out JsonElement cn) && cn.ValueKind == JsonValueKind.String
                ? cn.GetString() ?? "Unknown"
                : "Unknown";
            string city = root.TryGetProperty("city", out JsonElement ci) && ci.ValueKind == JsonValueKind.String
                ? ci.GetString() ?? string.Empty
                : string.Empty;

            return new GeoLocationInfo(code, country, city, "ipwho.is");
        }
        catch
        {
            return null;
        }
    }

    private static string? ResolveMmdbPath(string? explicitPath)
    {
        if (!string.IsNullOrWhiteSpace(explicitPath))
        {
            if (!File.Exists(explicitPath))
                throw new FileNotFoundException($"GeoIP database not found: '{explicitPath}'.", explicitPath);
            return Path.GetFullPath(explicitPath);
        }

        string[] defaultLocations =
        {
            Path.Combine(Environment.CurrentDirectory, "GeoLite2-City.mmdb"),
            Path.Combine(Environment.CurrentDirectory, "GeoLite2-Country.mmdb"),
            Path.Combine(AppContext.BaseDirectory, "GeoLite2-City.mmdb"),
            Path.Combine(AppContext.BaseDirectory, "GeoLite2-Country.mmdb"),
            "/usr/share/GeoIP/GeoLite2-City.mmdb",
            "/usr/share/GeoIP/GeoLite2-Country.mmdb",
            "/var/lib/GeoIP/GeoLite2-City.mmdb",
            "/var/lib/GeoIP/GeoLite2-Country.mmdb"
        };

        return defaultLocations.FirstOrDefault(File.Exists);
    }

    private static bool IsPrivateOrReserved(IPAddress ip)
    {
        if (IPAddress.IsLoopback(ip))
            return true;

        if (ip.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork)
        {
            byte[] b = ip.GetAddressBytes();
            // Includes 169.254.0.0/16 used by Valve SDR FakeIPs
            return b[0] == 10
                || (b[0] == 172 && b[1] >= 16 && b[1] <= 31)
                || (b[0] == 192 && b[1] == 168)
                || (b[0] == 169 && b[1] == 254)
                || b[0] == 127;
        }

        return ip.IsIPv6LinkLocal || ip.IsIPv6SiteLocal;
    }

    public void Dispose()
    {
        _mmdbReader?.Dispose();
        _httpClient.Dispose();
    }
}
