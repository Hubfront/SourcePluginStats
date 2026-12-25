// SPDX-License-Identifier: GPL-3.0-or-later

using System.Text;
using SourcePluginStats.Cli;
using SourcePluginStats.GeoIp;
using SourcePluginStats.Models;
using SourcePluginStats.Reporting;
using SourcePluginStats.Sources;
using SourcePluginStats.Storage;

namespace SourcePluginStats;

/// <summary>
/// Application entry point and core analysis pipeline for <c>SourcePluginStats</c>.
/// Coordinates scan source execution, <c>A2S_RULES</c> ConVar matching, SQLite historical diffing,
/// selective GeoIP resolution, and multi-format report generation.
/// </summary>
public static class Program
{
    /// <summary>
    /// CLI entry point. Writes operational diagnostics to <c>stderr</c> and the final console report to <c>stdout</c>.
    /// </summary>
    /// <returns>
    /// <c>0</c> on success, <c>2</c> on invalid CLI usage, <c>130</c> on <c>SIGINT</c> cancellation, or <c>1</c> on fatal errors.
    /// </returns>
    public static async Task<int> Main(string[] args)
    {
        Console.OutputEncoding = Encoding.UTF8;

        // --- 1. Parse & validate command-line options ---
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

        // --- 2. Wire graceful Ctrl+C / SIGINT cancellation ---
        using var cts = new CancellationTokenSource();
        Console.CancelKeyPress += (_, e) =>
        {
            e.Cancel = true;
            Console.Error.WriteLine("Interrupt received (SIGINT) – cancelling active scan...");
            cts.Cancel();
        };

        try
        {
            // --- 3. Initialize SQLite persistence, GeoIP resolver, & active scan source ---
            using var database = new StatsDatabase(options.DatabasePath);
            using var geoIp = new GeoIpResolver(database, options.GeoIpMmdbPath, options.UseGeoIpApiFallback);

            IServerScanSource scanSource = CreateScanSource(options);
            Dictionary<string, HistoricalServerRecord> history = database.LoadPluginHistory(options.PluginName);

            // --- 4. Execute scan, evaluate plugin matches, & persist updated history ---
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

            // --- 5. Emit Console (stdout), Markdown, and JSON reports ---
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

            // Return exit code 1 only when Master Server errors prevented scanning any endpoints at all.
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

    /// <summary>
    /// Selects the scan source implementation: offline dump import (<c>-fromfile</c>),
    /// external <c>Blaster.CLI</c> subprocess (<c>-blaster</c>), or default in-process <c>CliServerQuerier</c>.
    /// </summary>
    private static IServerScanSource CreateScanSource(CliOptions options)
    {
        if (options.InputFiles.Count > 0)
        {
            // Only filter imported dump files by AppID when --appids was explicitly supplied on the command line.
            return new JsonFileScanSource(
                options.InputFiles,
                options.AppIdsExplicitlySet ? options.AppIds : null);
        }

        if (!string.IsNullOrWhiteSpace(options.BlasterCliPath))
            return new BlasterCliStreamSource(options);

        return new DirectBlasterScanSource(options);
    }

    /// <summary>
    /// Streams all server records from <paramref name="scanSource"/>, matches public plugin ConVars against <c>A2S_RULES</c>,
    /// computes version/variable deltas against SQLite <paramref name="history"/>, resolves GeoIP locations for matches,
    /// and classifies known servers experiencing transient timeouts or Master Server absence.
    /// </summary>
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

        // --- Phase 1: Determine primary detection ConVar ---
        // Prefer the first -pluginvariable (unique public feature ConVar) over -pluginversion,
        // using -pluginversion as fallback detection only when no -pluginvariable was supplied.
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

        // --- Phase 2: Stream & classify incoming server query records ---
        await foreach (BlasterServerEntry entry in scanSource.ScanAsync(ct))
        {
            totalEntries++;

            // Entries without a server endpoint represent Master Server or transport-level failures.
            // Track failed AppIDs so known servers for those games are not falsely marked "unlisted" later.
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

            // Track unique endpoints so multi-file imports or overlapping Master Server listings are not double-counted.
            bool isFirstAppearance = seenEndpoints.Add(endpoint);

            // Handle endpoint-level transport, A2S_INFO, and A2S_RULES errors:
            // if the server was previously tracked in SQLite, record a diagnostic note instead of losing track of it.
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

            // Detect slim JSON dumps created with --no-rules (rules_count > 0 without an actual rules payload).
            if (entry.Rules is null)
            {
                if (entry.RulesCount is > 0)
                    slimEntriesWithoutRules++;
                continue;
            }

            if (isFirstAppearance)
                validRulesServers++;

            // A valid A2S_RULES response supersedes any transient query error recorded from an earlier duplicate entry.
            knownQueryErrors.Remove(endpoint);

            bool isPluginMatch = TryGetRuleCaseInsensitive(entry.Rules, detectionCvar, out _);

            if (isPluginMatch)
            {
                // Deduplicate active server entries when multiple dump files contain the same endpoint.
                if (matchedServers.Any(m => m.Endpoint.Equals(endpoint, StringComparison.OrdinalIgnoreCase)))
                    continue;

                removedPluginServers.Remove(endpoint);

                // Extract optional version string and all configured -pluginvariable values from A2S_RULES.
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

                // Compare against SQLite history to distinguish genuinely new servers from returning ones
                // and to capture version upgrades or ConVar configuration changes.
                bool isNew = !history.TryGetValue(endpoint, out HistoricalServerRecord? prevRecord);
                string? previousVersion = null;
                var variableChanges = new List<VariableChangeInfo>();

                if (!isNew && prevRecord is not null)
                {
                    // Preserve a previously recorded version if the user omitted -pluginversion on this run;
                    // otherwise record a version transition whenever the string changed.
                    if (!hasVersionCvarConfigured && !string.IsNullOrWhiteSpace(prevRecord.PluginVersion))
                    {
                        pluginVersion = prevRecord.PluginVersion;
                    }
                    else if (hasVersionCvarConfigured &&
                             !string.Equals(prevRecord.PluginVersion, pluginVersion, StringComparison.Ordinal))
                    {
                        previousVersion = prevRecord.PluginVersion;
                    }

                    // Only flag a variable change if that ConVar was already tracked in the previous run,
                    // avoiding false change alerts when the user adds a new -pluginvariable flag on the CLI.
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

                // Fall back to historical SQLite metadata when --no-info skipped live A2S_INFO queries.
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
                // A previously active server answered A2S_RULES cleanly without exposing the detection ConVar
                // (e.g. plugin unloaded/uninstalled or IP:Port reassigned to another game server).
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

        // --- Phase 3: Resolve GeoIP exclusively for matched plugin servers ---
        // Running GeoIP after filtering avoids thousands of unnecessary lookups on non-matching public servers.
        foreach (MatchedPluginServer server in matchedServers)
        {
            server.Location = await geoIp.ResolveAsync(server.Ip, ct);
        }

        // --- Phase 4: Assemble final scan report & identify unlisted historical servers ---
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

        // Mark previously active servers absent from the current scan as "unlisted", unless the Master Server
        // query for their AppID failed (in which case absence simply reflects the upstream outage).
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

    /// <summary>
    /// Records an A2S query/timeout note for <paramref name="endpoint"/> only if it exists in SQLite history
    /// and has not already matched via a duplicate entry in the current scan.
    /// </summary>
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

    /// <summary>
    /// Looks up a ConVar in <paramref name="rules"/> case-insensitively, using a fast dictionary lookup first
    /// and falling back to a linear scan if the dictionary was created with an ordinal comparer.
    /// </summary>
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
