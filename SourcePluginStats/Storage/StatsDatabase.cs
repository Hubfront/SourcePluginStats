// SPDX-License-Identifier: GPL-3.0-or-later

using System.Globalization;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using SourcePluginStats.Models;

namespace SourcePluginStats.Storage;

/// <summary>
/// Persists historical server sightings per plugin in SQLite so temporary A2S timeouts
/// never cause previously discovered servers to be misreported as "new" on subsequent runs.
/// </summary>
public sealed class StatsDatabase : IDisposable
{
    private readonly SqliteConnection _connection;

    /// <summary>
    /// Opens (or creates) the SQLite statistics database at <paramref name="databasePath"/>
    /// and ensures all tracking and cache tables exist.
    /// </summary>
    public StatsDatabase(string databasePath)
    {
        string fullPath = Path.GetFullPath(databasePath);
        string? directory = Path.GetDirectoryName(fullPath);
        if (!string.IsNullOrEmpty(directory))
            Directory.CreateDirectory(directory);

        var builder = new SqliteConnectionStringBuilder
        {
            DataSource = fullPath,
            Mode = SqliteOpenMode.ReadWriteCreate
        };

        _connection = new SqliteConnection(builder.ToString());
        _connection.Open();
        InitializeSchema();
    }

    /// <summary>
    /// Enables Write-Ahead Logging (WAL) for crash-safe atomic transactions and creates
    /// the <c>scan_runs</c>, <c>plugin_servers</c>, and <c>geoip_cache</c> tables if missing.
    /// </summary>
    private void InitializeSchema()
    {
        using SqliteCommand cmd = _connection.CreateCommand();
        cmd.CommandText = """
            PRAGMA journal_mode = WAL;
            PRAGMA foreign_keys = ON;

            CREATE TABLE IF NOT EXISTS scan_runs (
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                plugin_name TEXT NOT NULL,
                detection_cvar TEXT NOT NULL,
                version_cvar TEXT NOT NULL,
                variable_cvars_json TEXT NOT NULL,
                source_description TEXT NOT NULL,
                started_utc TEXT NOT NULL,
                finished_utc TEXT NOT NULL,
                total_entries INTEGER NOT NULL,
                unique_endpoints INTEGER NOT NULL,
                valid_rules_servers INTEGER NOT NULL,
                rules_error_servers INTEGER NOT NULL,
                info_error_servers INTEGER NOT NULL,
                active_servers INTEGER NOT NULL,
                new_servers INTEGER NOT NULL
            );

            CREATE TABLE IF NOT EXISTS plugin_servers (
                plugin_name TEXT NOT NULL,
                endpoint TEXT NOT NULL,
                ip TEXT NOT NULL,
                port INTEGER NOT NULL,
                appid INTEGER NOT NULL,
                game_name TEXT NOT NULL,
                server_name TEXT NOT NULL,
                os TEXT NOT NULL,
                plugin_version TEXT NOT NULL,
                variables_json TEXT NOT NULL,
                country_code TEXT NOT NULL,
                country_name TEXT NOT NULL,
                city_name TEXT NOT NULL,
                geo_provider TEXT NOT NULL,
                first_seen_utc TEXT NOT NULL,
                last_seen_utc TEXT NOT NULL,
                last_status TEXT NOT NULL,
                times_seen INTEGER NOT NULL DEFAULT 1,
                PRIMARY KEY (plugin_name, endpoint)
            );

            CREATE INDEX IF NOT EXISTS idx_plugin_servers_plugin
                ON plugin_servers (plugin_name, last_status);

            CREATE TABLE IF NOT EXISTS geoip_cache (
                ip TEXT PRIMARY KEY,
                country_code TEXT NOT NULL,
                country_name TEXT NOT NULL,
                city_name TEXT NOT NULL,
                provider TEXT NOT NULL,
                updated_utc TEXT NOT NULL
            );
            """;
        cmd.ExecuteNonQuery();
    }

    /// <summary>
    /// Loads all previously recorded server sightings for <paramref name="pluginName"/> keyed case-insensitively by endpoint.
    /// </summary>
    public Dictionary<string, HistoricalServerRecord> LoadPluginHistory(string pluginName)
    {
        var result = new Dictionary<string, HistoricalServerRecord>(StringComparer.OrdinalIgnoreCase);

        using SqliteCommand cmd = _connection.CreateCommand();
        cmd.CommandText = """
            SELECT endpoint, ip, port, appid, game_name, server_name, os,
                   plugin_version, variables_json,
                   country_code, country_name, city_name, geo_provider,
                   first_seen_utc, last_seen_utc, last_status, times_seen
            FROM plugin_servers
            WHERE plugin_name = $pluginName;
            """;
        cmd.Parameters.AddWithValue("$pluginName", pluginName);

        using SqliteDataReader reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            string endpoint = reader.GetString(0);
            result[endpoint] = new HistoricalServerRecord
            {
                Endpoint = endpoint,
                Ip = reader.GetString(1),
                Port = reader.GetInt32(2),
                AppId = reader.GetInt32(3),
                GameName = reader.GetString(4),
                ServerName = reader.GetString(5),
                Os = reader.GetString(6),
                PluginVersion = reader.GetString(7),
                Variables = DeserializeVariables(reader.GetString(8)),
                Location = new GeoLocationInfo(
                    reader.GetString(9),
                    reader.GetString(10),
                    reader.GetString(11),
                    reader.GetString(12)),
                FirstSeenUtc = ParseIsoUtc(reader.GetString(13)),
                LastSeenUtc = ParseIsoUtc(reader.GetString(14)),
                LastStatus = reader.GetString(15),
                TimesSeen = reader.GetInt32(16)
            };
        }

        return result;
    }

    /// <summary>
    /// Attempts to read a cached GeoIP entry for <paramref name="ip"/> that is no older than <paramref name="maxAgeDays"/>.
    /// </summary>
    public bool TryGetCachedGeoIp(string ip, int maxAgeDays, out GeoLocationInfo? location)
    {
        location = null;

        using SqliteCommand cmd = _connection.CreateCommand();
        cmd.CommandText = """
            SELECT country_code, country_name, city_name, provider, updated_utc
            FROM geoip_cache
            WHERE ip = $ip;
            """;
        cmd.Parameters.AddWithValue("$ip", ip);

        using SqliteDataReader reader = cmd.ExecuteReader();
        if (!reader.Read())
            return false;

        // Treat stale entries as cache misses so relocated server IPs refresh automatically after maxAgeDays.
        DateTime updatedUtc = ParseIsoUtc(reader.GetString(4));
        if ((DateTime.UtcNow - updatedUtc).TotalDays > maxAgeDays)
            return false;

        location = new GeoLocationInfo(
            reader.GetString(0),
            reader.GetString(1),
            reader.GetString(2),
            reader.GetString(3));
        return true;
    }

    /// <summary>
    /// Inserts or refreshes a resolved GeoIP cache record with the current UTC timestamp.
    /// </summary>
    public void UpsertCachedGeoIp(string ip, GeoLocationInfo location)
    {
        using SqliteCommand cmd = _connection.CreateCommand();
        cmd.CommandText = """
            INSERT INTO geoip_cache (ip, country_code, country_name, city_name, provider, updated_utc)
            VALUES ($ip, $code, $country, $city, $provider, $updated)
            ON CONFLICT(ip) DO UPDATE SET
                country_code = excluded.country_code,
                country_name = excluded.country_name,
                city_name = excluded.city_name,
                provider = excluded.provider,
                updated_utc = excluded.updated_utc;
            """;
        cmd.Parameters.AddWithValue("$ip", ip);
        cmd.Parameters.AddWithValue("$code", location.CountryCode);
        cmd.Parameters.AddWithValue("$country", location.CountryName);
        cmd.Parameters.AddWithValue("$city", location.CityName);
        cmd.Parameters.AddWithValue("$provider", location.Provider);
        cmd.Parameters.AddWithValue("$updated", FormatIsoUtc(DateTime.UtcNow));
        cmd.ExecuteNonQuery();
    }

    /// <summary>
    /// Atomically persists the run audit row, upserts all active matched servers, and updates status flags
    /// (<c>query_error</c>, <c>removed</c>, <c>unlisted</c>) for known non-matching servers in one transaction.
    /// </summary>
    public void SaveScanRun(ScanRunReport report)
    {
        using SqliteTransaction tx = _connection.BeginTransaction();

        // --- 1. Append scan summary row to audit history ---
        using (SqliteCommand runCmd = _connection.CreateCommand())
        {
            runCmd.Transaction = tx;
            runCmd.CommandText = """
                INSERT INTO scan_runs (
                    plugin_name, detection_cvar, version_cvar, variable_cvars_json, source_description,
                    started_utc, finished_utc, total_entries, unique_endpoints,
                    valid_rules_servers, rules_error_servers, info_error_servers,
                    active_servers, new_servers
                )
                VALUES (
                    $pluginName, $detectionCvar, $versionCvar, $varsJson, $sourceDesc,
                    $started, $finished, $totalEntries, $uniqueEndpoints,
                    $validRules, $rulesErrors, $infoErrors,
                    $activeServers, $newServers
                );
                """;
            runCmd.Parameters.AddWithValue("$pluginName", report.PluginName);
            runCmd.Parameters.AddWithValue("$detectionCvar", report.DetectionCvar);
            runCmd.Parameters.AddWithValue("$versionCvar", report.PluginVersionCvar);
            runCmd.Parameters.AddWithValue("$varsJson", JsonSerializer.Serialize(report.PluginVariableCvars));
            runCmd.Parameters.AddWithValue("$sourceDesc", report.SourceDescription);
            runCmd.Parameters.AddWithValue("$started", FormatIsoUtc(report.StartedUtc));
            runCmd.Parameters.AddWithValue("$finished", FormatIsoUtc(report.FinishedUtc));
            runCmd.Parameters.AddWithValue("$totalEntries", report.TotalEntriesRead);
            runCmd.Parameters.AddWithValue("$uniqueEndpoints", report.UniqueEndpointsScanned);
            runCmd.Parameters.AddWithValue("$validRules", report.ValidRulesServers);
            runCmd.Parameters.AddWithValue("$rulesErrors", report.RulesErrorServers);
            runCmd.Parameters.AddWithValue("$infoErrors", report.InfoErrorServers);
            runCmd.Parameters.AddWithValue("$activeServers", report.ActiveServers.Count);
            runCmd.Parameters.AddWithValue("$newServers", report.NewServers.Count);
            runCmd.ExecuteNonQuery();
        }

        // --- 2. Upsert active plugin servers ---
        // Note: ON CONFLICT intentionally leaves first_seen_utc untouched so the original discovery date is preserved.
        foreach (MatchedPluginServer srv in report.ActiveServers)
        {
            using SqliteCommand upsertCmd = _connection.CreateCommand();
            upsertCmd.Transaction = tx;
            upsertCmd.CommandText = """
                INSERT INTO plugin_servers (
                    plugin_name, endpoint, ip, port, appid, game_name, server_name, os,
                    plugin_version, variables_json,
                    country_code, country_name, city_name, geo_provider,
                    first_seen_utc, last_seen_utc, last_status, times_seen
                )
                VALUES (
                    $pluginName, $endpoint, $ip, $port, $appid, $gameName, $serverName, $os,
                    $version, $varsJson,
                    $cc, $cn, $city, $provider,
                    $firstSeen, $lastSeen, 'active', $timesSeen
                )
                ON CONFLICT(plugin_name, endpoint) DO UPDATE SET
                    ip = excluded.ip,
                    port = excluded.port,
                    appid = excluded.appid,
                    game_name = excluded.game_name,
                    server_name = excluded.server_name,
                    os = excluded.os,
                    plugin_version = excluded.plugin_version,
                    variables_json = excluded.variables_json,
                    country_code = excluded.country_code,
                    country_name = excluded.country_name,
                    city_name = excluded.city_name,
                    geo_provider = excluded.geo_provider,
                    last_seen_utc = excluded.last_seen_utc,
                    last_status = 'active',
                    times_seen = excluded.times_seen;
                """;
            upsertCmd.Parameters.AddWithValue("$pluginName", report.PluginName);
            upsertCmd.Parameters.AddWithValue("$endpoint", srv.Endpoint);
            upsertCmd.Parameters.AddWithValue("$ip", srv.Ip);
            upsertCmd.Parameters.AddWithValue("$port", srv.Port);
            upsertCmd.Parameters.AddWithValue("$appid", srv.AppId);
            upsertCmd.Parameters.AddWithValue("$gameName", srv.GameName);
            upsertCmd.Parameters.AddWithValue("$serverName", srv.ServerName);
            upsertCmd.Parameters.AddWithValue("$os", srv.Os);
            upsertCmd.Parameters.AddWithValue("$version", srv.PluginVersion);
            upsertCmd.Parameters.AddWithValue("$varsJson", JsonSerializer.Serialize(srv.Variables));
            upsertCmd.Parameters.AddWithValue("$cc", srv.Location.CountryCode);
            upsertCmd.Parameters.AddWithValue("$cn", srv.Location.CountryName);
            upsertCmd.Parameters.AddWithValue("$city", srv.Location.CityName);
            upsertCmd.Parameters.AddWithValue("$provider", srv.Location.Provider);
            upsertCmd.Parameters.AddWithValue("$firstSeen", FormatIsoUtc(srv.FirstSeenUtc));
            upsertCmd.Parameters.AddWithValue("$lastSeen", FormatIsoUtc(srv.LastSeenUtc));
            upsertCmd.Parameters.AddWithValue("$timesSeen", srv.TimesSeen);
            upsertCmd.ExecuteNonQuery();
        }

        // --- 3. Update status markers on non-matching historical servers without overwriting last_seen_utc ---
        UpdateKnownServerStatuses(tx, report.PluginName, report.KnownServersWithQueryError, "query_error");
        UpdateKnownServerStatuses(tx, report.PluginName, report.RemovedPluginServers, "removed");
        UpdateKnownServerStatuses(tx, report.PluginName, report.UnlistedKnownServers, "unlisted");

        tx.Commit();
    }

    /// <summary>
    /// Updates <c>last_status</c> for a batch of known servers inside an open transaction while keeping their historical metadata intact.
    /// </summary>
    private void UpdateKnownServerStatuses(
        SqliteTransaction tx,
        string pluginName,
        IEnumerable<KnownServerStatusNote> notes,
        string newStatus)
    {
        foreach (KnownServerStatusNote note in notes)
        {
            using SqliteCommand cmd = _connection.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = """
                UPDATE plugin_servers
                SET last_status = $status
                WHERE plugin_name = $pluginName AND endpoint = $endpoint;
                """;
            cmd.Parameters.AddWithValue("$status", newStatus);
            cmd.Parameters.AddWithValue("$pluginName", pluginName);
            cmd.Parameters.AddWithValue("$endpoint", note.Endpoint);
            cmd.ExecuteNonQuery();
        }
    }

    /// <summary>
    /// Deserializes the stored JSON dictionary of tracked ConVar values into a case-insensitive dictionary.
    /// </summary>
    private static Dictionary<string, string?> DeserializeVariables(string json)
    {
        if (string.IsNullOrWhiteSpace(json))
            return new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);

        try
        {
            var raw = JsonSerializer.Deserialize<Dictionary<string, string?>>(json);
            return raw is not null
                ? new Dictionary<string, string?>(raw, StringComparer.OrdinalIgnoreCase)
                : new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        }
        catch
        {
            return new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        }
    }

    /// <summary>Formats a <see cref="DateTime"/> in ISO-8601 round-trip UTC notation (<c>O</c>) for SQLite storage.</summary>
    private static string FormatIsoUtc(DateTime utc) =>
        utc.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture);

    /// <summary>Parses an ISO-8601 timestamp column back into a normalized UTC <see cref="DateTime"/>.</summary>
    private static DateTime ParseIsoUtc(string value) =>
        DateTime.Parse(value, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind).ToUniversalTime();

    /// <inheritdoc />
    public void Dispose() => _connection.Dispose();
}
