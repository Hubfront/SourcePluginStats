// SPDX-License-Identifier: GPL-3.0-or-later

using System.Text;
using SourcePluginStats.Cli;
using SourcePluginStats.GeoIp;
using SourcePluginStats.Models;
using SourcePluginStats.Reporting;
using SourcePluginStats.Sources;
using SourcePluginStats.Storage;

namespace SourcePluginStats;

public static class Program
{
    public static async Task<int> Main(string[] args)
    {
        Console.OutputEncoding = Encoding.UTF8;

        if (!CliOptions.TryParse(args, out CliOptions options, out string? parseError))
        {
            await Console.Error.WriteLineAsync($"Error: {parseError}");
            await Console.Error.WriteLineAsync("Run with --help for usage examples and options.");
            return 2;
        }

        if (options.ShowHelp)
        {
            CliOptions.PrintUsage();
            return 0;
        }

        using var cts = new CancellationTokenSource();
        Console.CancelKeyPress += (_, e) =>
        {
            e.Cancel = true;
            Console.Error.WriteLine("Interrupt received (SIGINT) – cancelling active scan...");
            cts.Cancel();
        };

        try
        {
            using var database = new StatsDatabase(options.DatabasePath);
            using var geoIp = new GeoIpResolver(database, options.GeoIpMmdbPath, options.UseGeoIpApiFallback);

            IServerScanSource scanSource = CreateScanSource(options);
            Dictionary<string, HistoricalServerRecord> history = database.LoadPluginHistory(options.PluginName);

            DateTime startedUtc = DateTime.UtcNow;
            await Console.Error.WriteLineAsync(
                $"[SourcePluginStats] Starting scan for '{options.PluginName}' via {scanSource.SourceDescription} ...");

            ScanRunReport report = await ExecuteScanAndAnalyzeAsync(
                options,
                scanSource,
                history,
                geoIp,
                startedUtc,
                cts.Token);

            foreach (string globalErr in report.GlobalErrors)
            {
                await Console.Error.WriteLineAsync($"[SourcePluginStats] WARNING: {globalErr}");
            }

            database.SaveScanRun(report);

            Console.Write(StatsReportBuilder.BuildConsoleReport(report, geoIp.ActiveModeDescription));

            if (!string.IsNullOrWhiteSpace(options.MarkdownReportPath))
            {
                string? dir = Path.GetDirectoryName(Path.GetFullPath(options.MarkdownReportPath));
                if (!string.IsNullOrEmpty(dir))
                    Directory.CreateDirectory(dir);

                string md = StatsReportBuilder.BuildMarkdownReport(report, geoIp.ActiveModeDescription);
                await File.WriteAllTextAsync(options.MarkdownReportPath, md, Encoding.UTF8, cts.Token);
                await Console.Error.WriteLineAsync($"[SourcePluginStats] Markdown report written to: {options.MarkdownReportPath}");
            }

            if (!string.IsNullOrWhiteSpace(options.JsonReportPath))
            {
                await StatsReportBuilder.SaveJsonReportAsync(report, options.JsonReportPath, cts.Token);
                await Console.Error.WriteLineAsync($"[SourcePluginStats] JSON report written to: {options.JsonReportPath}");
            }

            return report.GlobalErrors.Count > 0 && report.UniqueEndpointsScanned == 0 ? 1 : 0;
        }
        catch (OperationCanceledException)
        {
            await Console.Error.WriteLineAsync("[SourcePluginStats] Cancelled.");
            return 130;
        }
        catch (Exception ex)
        {
            await Console.Error.WriteLineAsync($"[SourcePluginStats] Error: {ex.Message}");
            return 1;
        }
    }

    private static IServerScanSource CreateScanSource(CliOptions options)
    {
        if (options.InputFiles.Count > 0)
        {
            return new JsonFileScanSource(
                options.InputFiles,
                options.AppIdsExplicitlySet ? options.AppIds : null);
        }

        if (!string.IsNullOrWhiteSpace(options.BlasterCliPath))
            return new BlasterCliStreamSource(options);

        return new DirectBlasterScanSource(options);
    }

    private static async Task<ScanRunReport> ExecuteScanAndAnalyzeAsync(
        CliOptions options,
        IServerScanSource scanSource,
        Dictionary<string, HistoricalServerRecord> history,
        GeoIpResolver geoIp,
        DateTime startedUtc,
        CancellationToken ct)
    {
        int totalEntries = 0;
        int validRulesServers = 0;
        int rulesErrorServers = 0;
        int infoErrorServers = 0;
        int slimEntriesWithoutRules = 0;

        string detectionCvar = options.PluginVariableCvars.Count > 0
            ? options.PluginVariableCvars[0]
            : options.PluginVersionCvar;

        bool hasVersionCvarConfigured = !string.IsNullOrWhiteSpace(options.PluginVersionCvar);

        var globalErrors = new List<string>();
        var failedMasterAppIds = new HashSet<int>();
        bool allAppIdsFailed = false;

        var seenEndpoints = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var matchedServers = new List<MatchedPluginServer>();
        var knownQueryErrors = new Dictionary<string, KnownServerStatusNote>(StringComparer.OrdinalIgnoreCase);
        var removedPluginServers = new Dictionary<string, KnownServerStatusNote>(StringComparer.OrdinalIgnoreCase);

        await foreach (BlasterServerEntry entry in scanSource.ScanAsync(ct))
        {
            totalEntries++;

            string? endpoint = entry.Server?.Trim();
            if (string.IsNullOrEmpty(endpoint))
            {
                if (!string.IsNullOrEmpty(entry.Error))
                {
                    if (entry.AppId is > 0)
                    {
                        failedMasterAppIds.Add(entry.AppId.Value);
                        globalErrors.Add($"[AppID {entry.AppId.Value}] {entry.Error}");
                    }
                    else
                    {
                        allAppIdsFailed = true;
                        globalErrors.Add(entry.Error);
                    }
                }
                continue;
            }

            bool isFirstAppearance = seenEndpoints.Add(endpoint);

            if (!string.IsNullOrEmpty(entry.Error))
            {
                if (isFirstAppearance)
                    infoErrorServers++;

                RecordKnownQueryErrorIfNotMatched(
                    endpoint, history, matchedServers, knownQueryErrors,
                    entry.Info?.Name, entry.Info?.AppId ?? entry.AppId, "error", entry.Error);
                continue;
            }

            if (!string.IsNullOrEmpty(entry.InfoError))
            {
                if (isFirstAppearance)
                    infoErrorServers++;

                RecordKnownQueryErrorIfNotMatched(
                    endpoint, history, matchedServers, knownQueryErrors,
                    entry.Info?.Name, entry.Info?.AppId ?? entry.AppId, "info_error", entry.InfoError);
                continue;
            }

            if (!string.IsNullOrEmpty(entry.RulesError))
            {
                if (isFirstAppearance)
                    rulesErrorServers++;

                RecordKnownQueryErrorIfNotMatched(
                    endpoint, history, matchedServers, knownQueryErrors,
                    entry.Info?.Name, entry.Info?.AppId ?? entry.AppId, "rules_error", entry.RulesError);
                continue;
            }

            if (entry.Rules is null)
            {
                if (entry.RulesCount is > 0)
                    slimEntriesWithoutRules++;
                continue;
            }

            if (isFirstAppearance)
                validRulesServers++;

            knownQueryErrors.Remove(endpoint);

            bool isPluginMatch = TryGetRuleCaseInsensitive(entry.Rules, detectionCvar, out _);

            if (isPluginMatch)
            {
                if (matchedServers.Any(m => m.Endpoint.Equals(endpoint, StringComparison.OrdinalIgnoreCase)))
                    continue;

                removedPluginServers.Remove(endpoint);

                string pluginVersion = "n/a";
                if (hasVersionCvarConfigured &&
                    TryGetRuleCaseInsensitive(entry.Rules, options.PluginVersionCvar, out string? rawPluginVersion) &&
                    !string.IsNullOrWhiteSpace(rawPluginVersion))
                {
                    pluginVersion = rawPluginVersion.Trim();
                }

                var extractedVars = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
                foreach (string varCvar in options.PluginVariableCvars)
                {
                    extractedVars[varCvar] = TryGetRuleCaseInsensitive(entry.Rules, varCvar, out string? val)
                        ? val?.Trim()
                        : null;
                }

                (string ip, int port) = GeoIpResolver.SplitEndpoint(endpoint);
                DateTime nowUtc = DateTime.UtcNow;

                bool isNew = !history.TryGetValue(endpoint, out HistoricalServerRecord? prevRecord);
                string? previousVersion = null;
                var variableChanges = new List<VariableChangeInfo>();

                if (!isNew && prevRecord is not null)
                {
                    if (!hasVersionCvarConfigured && !string.IsNullOrWhiteSpace(prevRecord.PluginVersion))
                    {
                        pluginVersion = prevRecord.PluginVersion;
                    }
                    else if (hasVersionCvarConfigured &&
                             !string.Equals(prevRecord.PluginVersion, pluginVersion, StringComparison.Ordinal))
                    {
                        previousVersion = prevRecord.PluginVersion;
                    }

                    foreach (string varCvar in options.PluginVariableCvars)
                    {
                        prevRecord.Variables.TryGetValue(varCvar, out string? oldVal);
                        extractedVars.TryGetValue(varCvar, out string? newVal);

                        if (prevRecord.Variables.ContainsKey(varCvar) &&
                            !string.Equals(oldVal, newVal, StringComparison.Ordinal))
                        {
                            variableChanges.Add(new VariableChangeInfo(varCvar, oldVal, newVal));
                        }
                    }
                }

                int effectiveAppId = (entry.Info?.AppId is > 0 ? entry.Info.AppId : entry.AppId)
                                     ?? prevRecord?.AppId
                                     ?? 0;

                string resolvedGameName = !string.IsNullOrWhiteSpace(entry.Info?.Game)
                    ? entry.Info.Game
                    : (!string.IsNullOrWhiteSpace(prevRecord?.GameName)
                        ? prevRecord.GameName
                        : GameCatalog.ResolveGameTitle(effectiveAppId));

                var matched = new MatchedPluginServer
                {
                    Endpoint = endpoint,
                    Ip = ip,
                    Port = port,
                    AppId = effectiveAppId,
                    GameName = resolvedGameName,
                    ServerName = entry.Info?.Name ?? prevRecord?.ServerName ?? string.Empty,
                    Map = entry.Info?.Map ?? string.Empty,
                    Os = entry.Info?.Os ?? prevRecord?.Os ?? string.Empty,
                    Players = entry.Info?.Players ?? 0,
                    MaxPlayers = entry.Info?.MaxPlayers ?? 0,
                    Bots = entry.Info?.Bots ?? 0,
                    GameVersion = entry.Info?.Version ?? string.Empty,
                    PluginVersion = pluginVersion,
                    Variables = extractedVars,
                    IsNew = isNew,
                    FirstSeenUtc = isNew ? nowUtc : prevRecord!.FirstSeenUtc,
                    LastSeenUtc = nowUtc,
                    TimesSeen = isNew ? 1 : prevRecord!.TimesSeen + 1,
                    PreviousPluginVersion = previousVersion
                };

                matched.ChangedVariables.AddRange(variableChanges);
                matchedServers.Add(matched);
            }
            else if (history.TryGetValue(endpoint, out HistoricalServerRecord? prev) &&
                     string.Equals(prev.LastStatus, "active", StringComparison.OrdinalIgnoreCase) &&
                     !matchedServers.Any(m => m.Endpoint.Equals(endpoint, StringComparison.OrdinalIgnoreCase)))
            {
                removedPluginServers[endpoint] = new KnownServerStatusNote(
                    endpoint,
                    entry.Info?.Name ?? prev.ServerName,
                    (entry.Info?.AppId is > 0 ? entry.Info.AppId : entry.AppId) ?? prev.AppId,
                    prev.PluginVersion,
                    prev.Location,
                    prev.LastSeenUtc,
                    "removed",
                    $"A2S_RULES received without '{detectionCvar}'");
            }
        }

        foreach (MatchedPluginServer server in matchedServers)
        {
            server.Location = await geoIp.ResolveAsync(server.Ip, ct);
        }

        var report = new ScanRunReport
        {
            PluginName = options.PluginName,
            DetectionCvar = detectionCvar,
            PluginVersionCvar = options.PluginVersionCvar,
            PluginVariableCvars = options.PluginVariableCvars,
            SourceDescription = scanSource.SourceDescription,
            StartedUtc = startedUtc,
            FinishedUtc = DateTime.UtcNow,
            IsInitialBaseline = history.Count == 0,
            TotalEntriesRead = totalEntries,
            UniqueEndpointsScanned = seenEndpoints.Count,
            ValidRulesServers = validRulesServers,
            RulesErrorServers = rulesErrorServers,
            InfoErrorServers = infoErrorServers,
            SlimEntriesWithoutRules = slimEntriesWithoutRules
        };

        report.GlobalErrors.AddRange(globalErrors);
        report.ActiveServers.AddRange(matchedServers);
        report.NewServers.AddRange(matchedServers.Where(s => s.IsNew));
        report.VersionChangedServers.AddRange(matchedServers.Where(s => s.PreviousPluginVersion is not null));
        report.VariableChangedServers.AddRange(matchedServers.Where(s => s.ChangedVariables.Count > 0));
        report.KnownServersWithQueryError.AddRange(knownQueryErrors.Values);
        report.RemovedPluginServers.AddRange(removedPluginServers.Values);

        foreach (HistoricalServerRecord prev in history.Values)
        {
            if (allAppIdsFailed || failedMasterAppIds.Contains(prev.AppId))
                continue;

            if (string.Equals(prev.LastStatus, "active", StringComparison.OrdinalIgnoreCase) &&
                !seenEndpoints.Contains(prev.Endpoint))
            {
                report.UnlistedKnownServers.Add(new KnownServerStatusNote(
                    prev.Endpoint,
                    prev.ServerName,
                    prev.AppId,
                    prev.PluginVersion,
                    prev.Location,
                    prev.LastSeenUtc,
                    "unlisted",
                    "Not listed by Master Server in current run"));
            }
        }

        return report;
    }

    private static void RecordKnownQueryErrorIfNotMatched(
        string endpoint,
        IReadOnlyDictionary<string, HistoricalServerRecord> history,
        IReadOnlyList<MatchedPluginServer> matchedServers,
        IDictionary<string, KnownServerStatusNote> knownQueryErrors,
        string? currentName,
        int? currentAppId,
        string category,
        string detail)
    {
        if (!history.TryGetValue(endpoint, out HistoricalServerRecord? prev))
            return;

        if (matchedServers.Any(m => m.Endpoint.Equals(endpoint, StringComparison.OrdinalIgnoreCase)))
            return;

        knownQueryErrors[endpoint] = new KnownServerStatusNote(
            endpoint,
            currentName ?? prev.ServerName,
            (currentAppId is > 0 ? currentAppId : null) ?? prev.AppId,
            prev.PluginVersion,
            prev.Location,
            prev.LastSeenUtc,
            category,
            detail);
    }

    private static bool TryGetRuleCaseInsensitive(
        Dictionary<string, string> rules,
        string key,
        out string? value)
    {
        if (rules.TryGetValue(key, out value))
            return true;

        foreach (var kvp in rules)
        {
            if (string.Equals(kvp.Key, key, StringComparison.OrdinalIgnoreCase))
            {
                value = kvp.Value;
                return true;
            }
        }

        value = null;
        return false;
    }
}
