// SPDX-License-Identifier: GPL-3.0-or-later

namespace SourcePluginStats.Models;

public sealed record GeoLocationInfo(
    string CountryCode,
    string CountryName,
    string CityName,
    string Provider)
{
    public static GeoLocationInfo Unknown { get; } = new("??", "Unknown", string.Empty, "none");

    public string FormatDisplay()
    {
        if (string.IsNullOrWhiteSpace(CountryCode) || CountryCode == "??")
            return "Unknown";

        return !string.IsNullOrWhiteSpace(CityName)
            ? $"{CountryCode} - {CountryName} ({CityName})"
            : $"{CountryCode} - {CountryName}";
    }
}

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

public sealed record VariableChangeInfo(string CvarName, string? OldValue, string? NewValue);

public sealed class MatchedPluginServer
{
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

    public required string PluginVersion { get; init; }
    public required Dictionary<string, string?> Variables { get; init; }

    public GeoLocationInfo Location { get; set; } = GeoLocationInfo.Unknown;

    public required bool IsNew { get; init; }
    public required DateTime FirstSeenUtc { get; init; }
    public required DateTime LastSeenUtc { get; init; }
    public required int TimesSeen { get; init; }

    public string? PreviousPluginVersion { get; init; }
    public List<VariableChangeInfo> ChangedVariables { get; } = new();
}

public sealed record KnownServerStatusNote(
    string Endpoint,
    string ServerName,
    int AppId,
    string LastKnownPluginVersion,
    GeoLocationInfo Location,
    DateTime LastSeenUtc,
    string StatusCategory,
    string Detail);

public sealed class ScanRunReport
{
    public required string PluginName { get; init; }
    public required string DetectionCvar { get; init; }
    public required string PluginVersionCvar { get; init; }
    public required IReadOnlyList<string> PluginVariableCvars { get; init; }
    public required string SourceDescription { get; init; }
    public required DateTime StartedUtc { get; init; }
    public required DateTime FinishedUtc { get; init; }
    public required bool IsInitialBaseline { get; init; }

    public int TotalEntriesRead { get; init; }
    public int UniqueEndpointsScanned { get; init; }
    public int ValidRulesServers { get; init; }
    public int RulesErrorServers { get; init; }
    public int InfoErrorServers { get; init; }
    public int SlimEntriesWithoutRules { get; init; }

    public List<string> GlobalErrors { get; } = new();
    public List<MatchedPluginServer> ActiveServers { get; } = new();
    public List<MatchedPluginServer> NewServers { get; } = new();
    public List<MatchedPluginServer> VersionChangedServers { get; } = new();
    public List<MatchedPluginServer> VariableChangedServers { get; } = new();

    public List<KnownServerStatusNote> KnownServersWithQueryError { get; } = new();
    public List<KnownServerStatusNote> RemovedPluginServers { get; } = new();
    public List<KnownServerStatusNote> UnlistedKnownServers { get; } = new();
}
