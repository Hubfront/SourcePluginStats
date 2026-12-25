// SPDX-License-Identifier: GPL-3.0-or-later

namespace SourcePluginStats.Models;

/// <summary>
/// Resolved geographic metadata for a server IP address, along with the lookup source
/// (<c>mmdb-city</c>, <c>mmdb-country</c>, <c>ipwho.is</c>, <c>local</c>, or <c>none</c>).
/// </summary>
public sealed record GeoLocationInfo(
    string CountryCode,
    string CountryName,
    string CityName,
    string Provider)
{
    /// <summary>
    /// Fallback sentinel used when an IP address cannot be resolved or GeoIP lookups are disabled.
    /// </summary>
    public static GeoLocationInfo Unknown { get; } = new("??", "Unknown", string.Empty, "none");

    /// <summary>
    /// Formats the location as <c>CC - Country (City)</c>, omitting the city suffix when unavailable.
    /// </summary>
    public string FormatDisplay()
    {
        if (string.IsNullOrWhiteSpace(CountryCode) || CountryCode == "??")
            return "Unknown";

        return !string.IsNullOrWhiteSpace(CityName)
            ? $"{CountryCode} - {CountryName} ({CityName})"
            : $"{CountryCode} - {CountryName}";
    }
}

/// <summary>
/// Historical snapshot of a previously discovered plugin server loaded from SQLite before a scan run.
/// Used to preserve <c>first_seen_utc</c>, detect version/ConVar changes, and classify transient timeouts.
/// </summary>
public sealed class HistoricalServerRecord
{
    public required string Endpoint { get; init; }
    public required string Ip { get; init; }
    public required int Port { get; init; }
    public required int AppId { get; init; }
    public required string GameName { get; init; }
    public required string ServerName { get; init; }
    public required string Os { get; init; }
    public required string PluginVersion { get; init; }
    public required Dictionary<string, string?> Variables { get; init; }
    public required GeoLocationInfo Location { get; init; }
    public required DateTime FirstSeenUtc { get; init; }
    public required DateTime LastSeenUtc { get; init; }
    public required string LastStatus { get; init; }
    public required int TimesSeen { get; init; }
}

/// <summary>
/// Represents a detected value transition for a tracked public ConVar on a known plugin server.
/// </summary>
public sealed record VariableChangeInfo(string CvarName, string? OldValue, string? NewValue);

/// <summary>
/// Represents an active game server that matched the configured plugin detection ConVar during the current scan,
/// enriched with historical tracking metadata, GeoIP location, and detected version/ConVar deltas.
/// </summary>
public sealed class MatchedPluginServer
{
    // --- Live / fallback server identity & A2S_INFO metadata ---
    public required string Endpoint { get; init; }
    public required string Ip { get; init; }
    public required int Port { get; init; }
    public required int AppId { get; init; }
    public required string GameName { get; init; }
    public required string ServerName { get; init; }
    public required string Map { get; init; }
    public required string Os { get; init; }
    public required int Players { get; init; }
    public required int MaxPlayers { get; init; }
    public required int Bots { get; init; }
    public required string GameVersion { get; init; }

    // --- Extracted A2S_RULES plugin state ---
    public required string PluginVersion { get; init; }
    public required Dictionary<string, string?> Variables { get; init; }

    // --- GeoIP & SQLite historical tracking ---
    public GeoLocationInfo Location { get; set; } = GeoLocationInfo.Unknown;

    public required bool IsNew { get; init; }
    public required DateTime FirstSeenUtc { get; init; }
    public required DateTime LastSeenUtc { get; init; }
    public required int TimesSeen { get; init; }

    // --- Delta tracking against the previous SQLite sighting ---
    public string? PreviousPluginVersion { get; init; }
    public List<VariableChangeInfo> ChangedVariables { get; } = new();
}

/// <summary>
/// Diagnostic status note for a previously known plugin server that did not match as active in the current run
/// (due to a temporary A2S error/timeout, missing detection ConVar in <c>A2S_RULES</c>, or Master Server absence).
/// </summary>
public sealed record KnownServerStatusNote(
    string Endpoint,
    string ServerName,
    int AppId,
    string LastKnownPluginVersion,
    GeoLocationInfo Location,
    DateTime LastSeenUtc,
    string StatusCategory,
    string Detail);

/// <summary>
/// Complete aggregated result of a single scan run, persisted to SQLite and rendered to Console, Markdown, and JSON reports.
/// </summary>
public sealed class ScanRunReport
{
    // --- Run configuration & timing metadata ---
    public required string PluginName { get; init; }
    public required string DetectionCvar { get; init; }
    public required string PluginVersionCvar { get; init; }
    public required IReadOnlyList<string> PluginVariableCvars { get; init; }
    public required string SourceDescription { get; init; }
    public required DateTime StartedUtc { get; init; }
    public required DateTime FinishedUtc { get; init; }

    /// <summary>
    /// True when SQLite had zero prior server records for this plugin before the current scan started.
    /// </summary>
    public required bool IsInitialBaseline { get; init; }

    // --- Raw scan counters ---
    public int TotalEntriesRead { get; init; }
    public int UniqueEndpointsScanned { get; init; }
    public int ValidRulesServers { get; init; }
    public int RulesErrorServers { get; init; }
    public int InfoErrorServers { get; init; }
    public int SlimEntriesWithoutRules { get; init; }

    // --- Categorized server outcomes ---
    public List<string> GlobalErrors { get; } = new();
    public List<MatchedPluginServer> ActiveServers { get; } = new();
    public List<MatchedPluginServer> NewServers { get; } = new();
    public List<MatchedPluginServer> VersionChangedServers { get; } = new();
    public List<MatchedPluginServer> VariableChangedServers { get; } = new();

    // --- Historical status diagnostics for non-matching known servers ---
    public List<KnownServerStatusNote> KnownServersWithQueryError { get; } = new();
    public List<KnownServerStatusNote> RemovedPluginServers { get; } = new();
    public List<KnownServerStatusNote> UnlistedKnownServers { get; } = new();
}
