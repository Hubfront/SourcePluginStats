// SPDX-License-Identifier: GPL-3.0-or-later

using System.Globalization;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using SourcePluginStats.Models;

namespace SourcePluginStats.Reporting;

/// <summary>
/// Formats a completed <see cref="ScanRunReport"/> into aligned console text (<c>stdout</c>),
/// Markdown tables (<c>-markdown</c>), and structured JSON (<c>-json</c>).
/// </summary>
public static class StatsReportBuilder
{
    /// <summary>
    /// Placeholder rendered when an optional secondary tracked ConVar is absent from a matched server's <c>A2S_RULES</c> response.
    /// </summary>
    private const string MissingRuleLabel = "<not in A2S_RULES>";

    /// <summary>
    /// Builds the human-readable plain-text summary and aligned server tables printed to <c>stdout</c>.
    /// </summary>
    public static string BuildConsoleReport(ScanRunReport report, string geoIpMode)
    {
        var sb = new StringBuilder();
        TimeSpan duration = report.FinishedUtc - report.StartedUtc;
        string versionCvarLabel = string.IsNullOrWhiteSpace(report.PluginVersionCvar)
            ? "(not specified)"
            : report.PluginVersionCvar;

        // --- Report header & scan configuration metadata ---
        sb.AppendLine(new string('=', 100));
        sb.AppendLine($"Plugin Statistics: {report.PluginName}");
        sb.AppendLine(new string('=', 100));
        sb.AppendLine($"Timestamp (UTC)      : {report.FinishedUtc:yyyy-MM-dd HH:mm:ss} (Duration: {duration.TotalSeconds:F1} s)");
        sb.AppendLine($"Source               : {report.SourceDescription}");
        sb.AppendLine($"GeoIP Mode           : {geoIpMode}");
        sb.AppendLine($"Detection ConVar     : {report.DetectionCvar}");
        sb.AppendLine($"Version ConVar       : {versionCvarLabel}");
        sb.AppendLine($"Tracked Variable(s)  : {(report.PluginVariableCvars.Count > 0 ? string.Join(", ", report.PluginVariableCvars) : "(none)")}");
        sb.AppendLine();

        // --- Master Server / transport-level errors (if any) ---
        if (report.GlobalErrors.Count > 0)
        {
            sb.AppendLine("!!! MASTER / SCAN ERRORS !!!");
            foreach (string err in report.GlobalErrors)
                sb.AppendLine($"  - {err}");
            sb.AppendLine();
        }

        // --- Overall scan counters ---
        sb.AppendLine("--- Scan Summary ---");
        sb.AppendLine($"Entries Read         : {report.TotalEntriesRead,7} (unique endpoints: {report.UniqueEndpointsScanned})");
        sb.AppendLine($"Valid A2S_RULES      : {report.ValidRulesServers,7}");
        sb.AppendLine($"Rules Errors/Timeouts: {report.RulesErrorServers,7}");
        sb.AppendLine($"Info Errors/Timeouts : {report.InfoErrorServers,7}");

        // Warn when an imported dump was created with Blaster.CLI --no-rules (contains rules_count without rules dictionary).
        if (report.SlimEntriesWithoutRules > 0)
            sb.AppendLine($"WARNING (Slim JSON)  : {report.SlimEntriesWithoutRules,7} entries contained 'rules_count' without a 'rules' payload!");
        sb.AppendLine($"Active Plugin Servers: {report.ActiveServers.Count,7}");
        sb.AppendLine(report.IsInitialBaseline
            ? $"New Plugin Servers   : {report.NewServers.Count,7} (initial baseline stored in SQLite)"
            : $"New Plugin Servers   : {report.NewServers.Count,7}");
        sb.AppendLine();

        // --- Aggregated distributions across active matched servers ---
        if (report.ActiveServers.Count > 0)
        {
            // 1. Breakdown by Valve AppID / Game
            sb.AppendLine("--- Distribution by Game / AppID ---");
            foreach (var grp in report.ActiveServers
                         .GroupBy(s => (s.AppId, Title: FormatGameLabel(s.AppId, s.GameName)))
                         .OrderByDescending(g => g.Count())
                         .ThenBy(g => g.Key.AppId))
            {
                double pct = 100.0 * grp.Count() / report.ActiveServers.Count;
                sb.AppendLine($"  AppID {grp.Key.AppId,-7} ({grp.Key.Title,-28}) : {grp.Count(),4} servers ({pct,5:F1} %)");
            }
            sb.AppendLine();

            // 2. Breakdown by public version ConVar (when -pluginversion was specified)
            if (!string.IsNullOrWhiteSpace(report.PluginVersionCvar))
            {
                sb.AppendLine($"--- Plugin Versions ({report.PluginVersionCvar}) ---");
                foreach (var grp in report.ActiveServers
                             .GroupBy(s => string.IsNullOrWhiteSpace(s.PluginVersion) ? "n/a" : s.PluginVersion)
                             .OrderByDescending(g => g.Count())
                             .ThenByDescending(g => g.Key, StringComparer.OrdinalIgnoreCase))
                {
                    double pct = 100.0 * grp.Count() / report.ActiveServers.Count;
                    sb.AppendLine($"  {grp.Key,-24} : {grp.Count(),4} servers ({pct,5:F1} %)");
                }
                sb.AppendLine();
            }

            // 3. Value distribution for each tracked public ConVar (-pluginvariable)
            foreach (string cvar in report.PluginVariableCvars)
            {
                sb.AppendLine($"--- Value Distribution for '{cvar}' ---");
                foreach (var grp in report.ActiveServers
                             .GroupBy(s => FormatVariableValue(s.Variables, cvar))
                             .OrderByDescending(g => g.Count())
                             .ThenBy(g => g.Key, StringComparer.OrdinalIgnoreCase))
                {
                    double pct = 100.0 * grp.Count() / report.ActiveServers.Count;
                    sb.AppendLine($"  {grp.Key,-28} : {grp.Count(),4} servers ({pct,5:F1} %)");
                }
                sb.AppendLine();
            }

            // 4. Country breakdown from cached GeoIP resolution
            sb.AppendLine("--- Locations (Country Breakdown) ---");
            foreach (var grp in report.ActiveServers
                         .GroupBy(s => (s.Location.CountryCode, s.Location.CountryName))
                         .OrderByDescending(g => g.Count())
                         .ThenBy(g => g.Key.CountryCode))
            {
                double pct = 100.0 * grp.Count() / report.ActiveServers.Count;
                string label = $"{grp.Key.CountryCode} - {grp.Key.CountryName}";
                sb.AppendLine($"  {Truncate(label, 28),-28} : {grp.Count(),4} servers ({pct,5:F1} %)");
            }
            sb.AppendLine();
        }

        // --- Newly discovered servers (or initial baseline listing) ---
        sb.AppendLine(report.IsInitialBaseline
            ? $"--- Newly Recorded Servers (Initial Baseline: {report.NewServers.Count}) ---"
            : $"--- New Servers Since Previous Runs ({report.NewServers.Count}) ---");

        if (report.NewServers.Count == 0)
            sb.AppendLine("  No new servers detected in this run.");
        else
            AppendServerTable(sb, report.NewServers, report.PluginVariableCvars);
        sb.AppendLine();

        // --- Version upgrades & ConVar value changes on previously tracked servers ---
        if (report.VersionChangedServers.Count > 0 || report.VariableChangedServers.Count > 0)
        {
            sb.AppendLine("--- Changes on Known Servers ---");
            foreach (MatchedPluginServer srv in report.VersionChangedServers)
            {
                sb.AppendLine($"  [Version]  {srv.Endpoint,-21} ({srv.Location.CountryCode}) : '{srv.PreviousPluginVersion}' -> '{srv.PluginVersion}' | {Truncate(SanitizeSingleLine(srv.ServerName), 36)}");
            }
            foreach (MatchedPluginServer srv in report.VariableChangedServers)
            {
                foreach (VariableChangeInfo change in srv.ChangedVariables)
                {
                    sb.AppendLine($"  [Variable] {srv.Endpoint,-21} ({srv.Location.CountryCode}) : {change.CvarName}: '{change.OldValue ?? MissingRuleLabel}' -> '{change.NewValue ?? MissingRuleLabel}'");
                }
            }
            sb.AppendLine();
        }

        // --- Full active server table ---
        // On the initial baseline run, NewServers already equals ActiveServers, so skip repeating the exact same table twice.
        if (!report.IsInitialBaseline && report.ActiveServers.Count > 0)
        {
            sb.AppendLine($"--- All Active Servers ({report.ActiveServers.Count}) ---");
            AppendServerTable(sb, report.ActiveServers, report.PluginVariableCvars);
            sb.AppendLine();
        }

        // --- Diagnostics for known servers that failed A2S queries or no longer expose the plugin ConVar ---
        if (report.KnownServersWithQueryError.Count > 0)
        {
            sb.AppendLine($"--- Known Plugin Servers with Query Error/Timeout in This Run ({report.KnownServersWithQueryError.Count}) ---");
            foreach (KnownServerStatusNote note in report.KnownServersWithQueryError.OrderBy(n => n.Endpoint))
            {
                sb.AppendLine($"  {note.Endpoint,-21} | App {note.AppId,-7} | {note.Location.CountryCode,-3} | last ver: {note.LastKnownPluginVersion,-10} | {Truncate(note.Detail, 48)}");
            }
            sb.AppendLine();
        }

        if (report.RemovedPluginServers.Count > 0)
        {
            sb.AppendLine($"--- Known Servers Answering A2S_RULES Without '{report.DetectionCvar}' ({report.RemovedPluginServers.Count}) ---");
            foreach (KnownServerStatusNote note in report.RemovedPluginServers.OrderBy(n => n.Endpoint))
            {
                sb.AppendLine($"  {note.Endpoint,-21} | App {note.AppId,-7} | {note.Location.CountryCode,-3} | prev ver: {note.LastKnownPluginVersion,-10} | {Truncate(SanitizeSingleLine(note.ServerName), 40)}");
            }
            sb.AppendLine();
        }

        return sb.ToString();
    }

    /// <summary>
    /// Builds a GitHub-Flavored Markdown report (<c>-markdown</c>) containing summary metadata,
    /// distribution tables, newly discovered servers, and all currently active plugin servers.
    /// </summary>
    public static string BuildMarkdownReport(ScanRunReport report, string geoIpMode)
    {
        var sb = new StringBuilder();

        // --- Markdown summary header ---
        sb.AppendLine($"# Plugin Statistics: {report.PluginName}");
        sb.AppendLine();
        sb.AppendLine($"* **Timestamp (UTC):** `{report.FinishedUtc:yyyy-MM-dd HH:mm:ss}`");
        sb.AppendLine($"* **Source:** `{report.SourceDescription}`");
        sb.AppendLine($"* **GeoIP:** `{geoIpMode}`");
        sb.AppendLine($"* **Detection ConVar:** `{report.DetectionCvar}`");
        if (!string.IsNullOrWhiteSpace(report.PluginVersionCvar))
            sb.AppendLine($"* **Version ConVar:** `{report.PluginVersionCvar}`");
        if (report.PluginVariableCvars.Count > 0)
            sb.AppendLine($"* **Tracked Variable(s):** `{string.Join("`, `", report.PluginVariableCvars)}`");
        sb.AppendLine($"* **Active Servers:** **{report.ActiveServers.Count}** (new: **{report.NewServers.Count}**)");
        sb.AppendLine($"* **Endpoints Scanned:** {report.UniqueEndpointsScanned} (`A2S_RULES` ok: {report.ValidRulesServers}, rules errors: {report.RulesErrorServers}, info errors: {report.InfoErrorServers})");
        sb.AppendLine();

        if (report.GlobalErrors.Count > 0)
        {
            sb.AppendLine("## Master / Scan Errors");
            sb.AppendLine();
            foreach (string err in report.GlobalErrors)
                sb.AppendLine($"* `{EscapeMd(err)}`");
            sb.AppendLine();
        }

        // --- Markdown distribution tables (invariant culture ensures '.' decimal separators) ---
        if (report.ActiveServers.Count > 0)
        {
            sb.AppendLine("## Games / AppIDs");
            sb.AppendLine();
            sb.AppendLine("| AppID | Game | Servers | Share |");
            sb.AppendLine("| ---: | :--- | ---: | ---: |");
            foreach (var grp in report.ActiveServers
                         .GroupBy(s => (s.AppId, Title: GameCatalog.ResolveGameTitle(s.AppId, s.GameName)))
                         .OrderByDescending(g => g.Count())
                         .ThenBy(g => g.Key.AppId))
            {
                double pct = 100.0 * grp.Count() / report.ActiveServers.Count;
                sb.AppendLine(CultureInfo.InvariantCulture, $"| {grp.Key.AppId} | {EscapeMd(grp.Key.Title)} | {grp.Count()} | {pct:F1} % |");
            }
            sb.AppendLine();

            if (!string.IsNullOrWhiteSpace(report.PluginVersionCvar))
            {
                sb.AppendLine($"## Versions (`{report.PluginVersionCvar}`)");
                sb.AppendLine();
                sb.AppendLine("| Version | Servers | Share |");
                sb.AppendLine("| :--- | ---: | ---: |");
                foreach (var grp in report.ActiveServers
                             .GroupBy(s => string.IsNullOrWhiteSpace(s.PluginVersion) ? "n/a" : s.PluginVersion)
                             .OrderByDescending(g => g.Count()))
                {
                    double pct = 100.0 * grp.Count() / report.ActiveServers.Count;
                    sb.AppendLine(CultureInfo.InvariantCulture, $"| `{EscapeMd(grp.Key)}` | {grp.Count()} | {pct:F1} % |");
                }
                sb.AppendLine();
            }

            foreach (string cvar in report.PluginVariableCvars)
            {
                sb.AppendLine($"## Value Distribution `{cvar}`");
                sb.AppendLine();
                sb.AppendLine("| Value | Servers | Share |");
                sb.AppendLine("| :--- | ---: | ---: |");
                foreach (var grp in report.ActiveServers
                             .GroupBy(s => FormatVariableValue(s.Variables, cvar))
                             .OrderByDescending(g => g.Count()))
                {
                    double pct = 100.0 * grp.Count() / report.ActiveServers.Count;
                    sb.AppendLine(CultureInfo.InvariantCulture, $"| `{EscapeMd(grp.Key)}` | {grp.Count()} | {pct:F1} % |");
                }
                sb.AppendLine();
            }
        }

        // --- Markdown server tables ---
        sb.AppendLine($"## New Servers ({report.NewServers.Count})");
        sb.AppendLine();
        if (report.NewServers.Count == 0)
            sb.AppendLine("_No new servers detected in this run._");
        else
            AppendMarkdownServerTable(sb, report.NewServers, report.PluginVariableCvars);
        sb.AppendLine();

        if (report.ActiveServers.Count > 0)
        {
            sb.AppendLine($"## All Active Servers ({report.ActiveServers.Count})");
            sb.AppendLine();
            AppendMarkdownServerTable(sb, report.ActiveServers, report.PluginVariableCvars);
        }

        return sb.ToString();
    }

    /// <summary>
    /// Serializes the full <see cref="ScanRunReport"/> object graph to an indented UTF-8 JSON file (<c>-json</c>).
    /// </summary>
    public static async Task SaveJsonReportAsync(ScanRunReport report, string outputPath, CancellationToken ct = default)
    {
        string? dir = Path.GetDirectoryName(Path.GetFullPath(outputPath));
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);

        // Relaxed escaping keeps international server hostnames and "&" in plugin titles human-readable.
        var options = new JsonSerializerOptions
        {
            WriteIndented = true,
            Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
        };

        await using var fs = new FileStream(outputPath, FileMode.Create, FileAccess.Write, FileShare.Read);
        await JsonSerializer.SerializeAsync(fs, report, options, ct);
    }

    /// <summary>
    /// Appends a fixed-width console table sorted deterministically by AppID, country code, and endpoint.
    /// </summary>
    private static void AppendServerTable(
        StringBuilder sb,
        IReadOnlyList<MatchedPluginServer> servers,
        IReadOnlyList<string> variableCvars)
    {
        string varHeader = variableCvars.Count > 0 ? string.Join(", ", variableCvars) : "Variables";
        sb.AppendLine($"  {"Server (IP:Port)",-21} | {"AppID",-7} | {"OS",-3} | {"Version",-12} | {Truncate(varHeader, 24),-24} | {"Location",-26} | {"Server Name"}");
        sb.AppendLine("  " + new string('-', 128));

        foreach (MatchedPluginServer srv in servers
                     .OrderBy(s => s.AppId)
                     .ThenBy(s => s.Location.CountryCode)
                     .ThenBy(s => s.Endpoint))
        {
            string varSummary = FormatVariablesInline(srv.Variables, variableCvars);
            string location = Truncate(srv.Location.FormatDisplay(), 26);
            string cleanName = SanitizeSingleLine(srv.ServerName);

            sb.AppendLine(
                $"  {srv.Endpoint,-21} | {srv.AppId,-7} | {FormatOs(srv.Os),-3} | {Truncate(srv.PluginVersion, 12),-12} | {Truncate(varSummary, 24),-24} | {location,-26} | {Truncate(cleanName, 36)}");
        }
    }

    /// <summary>
    /// Appends a Markdown server table with one dedicated column per tracked <c>-pluginvariable</c> ConVar.
    /// </summary>
    private static void AppendMarkdownServerTable(
        StringBuilder sb,
        IReadOnlyList<MatchedPluginServer> servers,
        IReadOnlyList<string> variableCvars)
    {
        string varHeader = variableCvars.Count > 0
            ? string.Join(" | ", variableCvars.Select(c => $"`{EscapeMd(c)}`")) + " | "
            : string.Empty;
        string varAlign = variableCvars.Count > 0
            ? string.Concat(Enumerable.Repeat(" :--- |", variableCvars.Count))
            : string.Empty;

        sb.AppendLine($"| Server | AppID | OS | Version | {varHeader}Location | Players | Server Name |");
        sb.AppendLine($"| :--- | ---: | :---: | :--- |{varAlign} :--- | ---: | :--- |");

        foreach (MatchedPluginServer srv in servers
                     .OrderBy(s => s.AppId)
                     .ThenBy(s => s.Location.CountryCode)
                     .ThenBy(s => s.Endpoint))
        {
            var varCells = new StringBuilder();
            foreach (string cvar in variableCvars)
                varCells.Append($"`{EscapeMd(FormatVariableValue(srv.Variables, cvar))}` | ");

            string players = srv.MaxPlayers > 0 ? $"{srv.Players}/{srv.MaxPlayers}" : "-";
            string name = EscapeMd(Truncate(SanitizeSingleLine(srv.ServerName), 45));
            string loc = EscapeMd(srv.Location.FormatDisplay());

            sb.AppendLine($"| `{srv.Endpoint}` | {srv.AppId} | {FormatOs(srv.Os)} | `{EscapeMd(srv.PluginVersion)}` | {varCells}{loc} | {players} | {name} |");
        }
    }

    /// <summary>
    /// Formats a tracked ConVar value, distinguishing empty strings (<c>&lt;empty&gt;</c>) from absent rules (<c>&lt;not in A2S_RULES&gt;</c>).
    /// </summary>
    private static string FormatVariableValue(IReadOnlyDictionary<string, string?> vars, string cvar)
    {
        if (vars.TryGetValue(cvar, out string? val) && val is not null)
            return val.Length == 0 ? "<empty>" : val;
        return MissingRuleLabel;
    }

    /// <summary>
    /// Formats one or multiple tracked ConVar values for compact single-column display in console tables.
    /// </summary>
    private static string FormatVariablesInline(IReadOnlyDictionary<string, string?> vars, IReadOnlyList<string> cvars)
    {
        if (cvars.Count == 0)
            return "-";
        if (cvars.Count == 1)
            return FormatVariableValue(vars, cvars[0]);
        return string.Join("; ", cvars.Select(c => $"{c}={FormatVariableValue(vars, c)}"));
    }

    /// <summary>Resolves and truncates a clean single-line game title for console breakdown columns.</summary>
    private static string FormatGameLabel(int appId, string gameName) =>
        Truncate(SanitizeSingleLine(GameCatalog.ResolveGameTitle(appId, gameName)), 28);

    /// <summary>Maps single-character A2S operating system codes (<c>l</c>, <c>w</c>, <c>m</c>/<c>o</c>) to 3-letter labels.</summary>
    private static string FormatOs(string? os) => os?.ToLowerInvariant() switch
    {
        "l" => "Lin",
        "w" => "Win",
        "m" or "o" => "Mac",
        _ => "?"
    };

    /// <summary>
    /// Strips control characters, embedded newlines/tabs, and zero-width BOMs commonly used as browser-sorting tricks
    /// in public game server hostnames so console and Markdown table rows stay intact.
    /// </summary>
    private static string SanitizeSingleLine(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return string.Empty;

        var sb = new StringBuilder(text.Length);
        foreach (char c in text)
        {
            if (c is '\r' or '\n' or '\t')
                sb.Append(' ');
            else if (!char.IsControl(c) && c != '\uFEFF')
                sb.Append(c);
        }
        return sb.ToString().Trim();
    }

    /// <summary>Escapes pipe delimiters and backticks so arbitrary server names or ConVar values cannot break Markdown tables.</summary>
    private static string EscapeMd(string text) =>
        text.Replace("|", "\\|", StringComparison.Ordinal)
            .Replace("`", "'", StringComparison.Ordinal);

    /// <summary>Truncates strings exceeding <paramref name="maxLen"/> characters with a trailing <c>...</c> ellipsis.</summary>
    private static string Truncate(string text, int maxLen)
    {
        if (string.IsNullOrEmpty(text) || text.Length <= maxLen)
            return text;
        return maxLen <= 3 ? text[..maxLen] : text[..(maxLen - 3)] + "...";
    }
}
