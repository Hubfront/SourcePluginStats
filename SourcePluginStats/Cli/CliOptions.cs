// SPDX-License-Identifier: GPL-3.0-or-later

using System.Globalization;
using Microsoft.Extensions.Logging;

namespace SourcePluginStats.Cli;

/// <summary>
/// Command-line configuration for SourcePluginStats.
/// Accepts all Blaster.CLI options with identical flag names (--appids, --transport,
/// --steam-webapi-key, --concurrency, --include-fakeip, --format, --no-info, etc.)
/// alongside plugin tracking options (-plugin, -pluginvariable, -pluginversion).
/// </summary>
public sealed class CliOptions
{
    // --- Plugin identification & ConVar matching options ---
    public string PluginName { get; set; } = string.Empty;
    public string PluginVersionCvar { get; set; } = string.Empty;
    public List<string> PluginVariableCvars { get; } = new();

    // --- Master Server authentication & transport options (Blaster.CLI compatible) ---
    public string? SteamWebApiKey { get; set; }
    public string? SteamUsername { get; set; }
    public string? SteamPassword { get; set; }

    public List<int> AppIds { get; } = new();
    public bool AppIdsExplicitlySet { get; private set; }

    public string Transport { get; set; } = "web-api";
    public bool TransportExplicitlySet { get; private set; }

    // --- A2S query behavior & diagnostic logging options ---
    public string Format { get; set; } = "list";
    public bool SkipInfo { get; set; }
    public int Concurrency { get; set; } = 10;
    public bool IncludeFakeIp { get; set; }
    public int? MaxServersPerHost { get; set; }
    public LogLevel LogLevel { get; set; } = LogLevel.Warning;

    // --- Scan input source & raw dump archiving options ---
    public string? BlasterCliPath { get; set; }
    public List<string> InputFiles { get; } = new();
    public string? SaveRawOutputPath { get; set; }

    // --- SQLite persistence, GeoIP, and report export options ---
    public string DatabasePath { get; set; } = "source_plugin_stats.db";
    public string? GeoIpMmdbPath { get; set; }
    public bool UseGeoIpApiFallback { get; set; } = true;

    public string? MarkdownReportPath { get; set; }
    public string? JsonReportPath { get; set; }
    public bool ShowHelp { get; set; }

    /// <summary>
    /// Parses command-line arguments, applies environment variable fallbacks (<c>BLASTER_*</c> and <c>STEAM_WEBAPI_KEY</c>),
    /// and validates required combinations for either live Master Server scans or offline <c>-fromfile</c> imports.
    /// </summary>
    /// <param name="args">Raw CLI argument array passed to <c>Main</c>.</param>
    /// <param name="options">Populated <see cref="CliOptions"/> instance when parsing succeeds.</param>
    /// <param name="errorMessage">Human-readable validation error message when parsing returns <c>false</c>.</param>
    /// <returns><c>true</c> if arguments are valid (or <c>--help</c> was requested); otherwise <c>false</c>.</returns>
    public static bool TryParse(string[] args, out CliOptions options, out string? errorMessage)
    {
        options = new CliOptions();
        errorMessage = null;

        // Invoking the binary without arguments prints usage instructions instead of failing with an error.
        if (args.Length == 0)
        {
            options.ShowHelp = true;
            return true;
        }

        // --- Phase 1: Parse individual CLI tokens ---
        for (int i = 0; i < args.Length; i++)
        {
            string rawArg = args[i];
            if (!rawArg.StartsWith('-'))
            {
                errorMessage = $"Unexpected positional argument: '{rawArg}'.";
                return false;
            }

            // Normalize single/double dashes, hyphens, and underscores so both Source-style (-pluginvariable)
            // and POSIX-style (--steam-webapi-key) flags resolve uniformly.
            string normalized = NormalizeFlag(rawArg);

            switch (normalized)
            {
                case "h":
                case "help":
                case "?":
                    options.ShowHelp = true;
                    return true;

                case "plugin":
                    if (!TryReadValue(args, ref i, rawArg, out string? pluginName, out errorMessage))
                        return false;
                    options.PluginName = pluginName!.Trim();
                    break;

                case "pluginversion":
                    if (!TryReadValue(args, ref i, rawArg, out string? versionCvar, out errorMessage))
                        return false;
                    options.PluginVersionCvar = versionCvar!.Trim();
                    break;

                case "pluginvariable":
                    if (!TryReadValue(args, ref i, rawArg, out string? variableCvar, out errorMessage))
                        return false;

                    // Preserve insertion order while deduplicating case-insensitively: index 0 acts as
                    // the primary plugin detection ConVar, and any remaining ConVars are recorded on matches.
                    foreach (string part in variableCvar!.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                    {
                        if (!options.PluginVariableCvars.Contains(part, StringComparer.OrdinalIgnoreCase))
                        {
                            options.PluginVariableCvars.Add(part);
                        }
                    }
                    break;

                case "apikey":
                case "steamwebapikey":
                    if (!TryReadValue(args, ref i, rawArg, out string? apiKey, out errorMessage))
                        return false;
                    options.SteamWebApiKey = apiKey!.Trim();
                    break;

                case "steamusername":
                    if (!TryReadValue(args, ref i, rawArg, out string? steamUser, out errorMessage))
                        return false;
                    options.SteamUsername = steamUser!.Trim();
                    break;

                case "steampassword":
                    if (!TryReadValue(args, ref i, rawArg, out string? steamPass, out errorMessage))
                        return false;
                    options.SteamPassword = steamPass;
                    break;

                case "appids":
                    // Consume all following non-flag tokens so both "--appids 500 550" (Blaster.CLI style)
                    // and "--appids 500,550" work interchangeably.
                    int consumed = 0;
                    while (i + 1 < args.Length && !args[i + 1].StartsWith('-'))
                    {
                        i++;
                        consumed++;
                        foreach (string token in args[i].Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                        {
                            if (!int.TryParse(token, NumberStyles.Integer, CultureInfo.InvariantCulture, out int appId) || appId <= 0)
                            {
                                errorMessage = $"Invalid AppID for {rawArg}: '{token}'.";
                                return false;
                            }
                            if (!options.AppIds.Contains(appId))
                            {
                                options.AppIds.Add(appId);
                            }
                        }
                    }
                    if (consumed == 0)
                    {
                        errorMessage = $"Option '{rawArg}' requires at least one AppID (e.g. --appids 500 550).";
                        return false;
                    }
                    options.AppIdsExplicitlySet = true;
                    break;

                case "format":
                    if (!TryReadValue(args, ref i, rawArg, out string? formatVal, out errorMessage))
                        return false;
                    string cleanFormat = formatVal!.Trim().ToLowerInvariant();
                    if (cleanFormat is not ("list" or "map" or "lines"))
                    {
                        errorMessage = $"Unknown --format value '{formatVal}'. Supported formats: list, map, lines.";
                        return false;
                    }
                    options.Format = cleanFormat;
                    break;

                case "noinfo":
                    options.SkipInfo = true;
                    break;

                case "norules":
                    // Reject --no-rules explicitly instead of running a scan that could never match any plugin ConVar.
                    errorMessage = "Option '--no-rules' cannot be used with SourcePluginStats because plugin detection relies on A2S_RULES queries.";
                    return false;

                case "transport":
                    if (!TryReadValue(args, ref i, rawArg, out string? transport, out errorMessage))
                        return false;
                    options.Transport = transport!.Trim();
                    options.TransportExplicitlySet = true;
                    break;

                case "concurrency":
                    if (!TryReadValue(args, ref i, rawArg, out string? concStr, out errorMessage))
                        return false;
                    if (!int.TryParse(concStr, NumberStyles.Integer, CultureInfo.InvariantCulture, out int conc) || conc <= 0)
                    {
                        errorMessage = $"Invalid concurrency value for {rawArg}: '{concStr}'.";
                        return false;
                    }
                    options.Concurrency = conc;
                    break;

                case "includefakeip":
                    options.IncludeFakeIp = true;
                    break;

                case "maxserversperhost":
                    if (!TryReadValue(args, ref i, rawArg, out string? mpsStr, out errorMessage))
                        return false;
                    if (!int.TryParse(mpsStr, NumberStyles.Integer, CultureInfo.InvariantCulture, out int mps) || mps < 0)
                    {
                        errorMessage = $"Invalid value for {rawArg}: '{mpsStr}'.";
                        return false;
                    }
                    options.MaxServersPerHost = mps;
                    break;

                case "loglevel":
                    if (!TryReadValue(args, ref i, rawArg, out string? levelStr, out errorMessage))
                        return false;
                    options.LogLevel = levelStr!.Trim().ToLowerInvariant() switch
                    {
                        "trace" => LogLevel.Trace,
                        "debug" => LogLevel.Debug,
                        "info" or "information" => LogLevel.Information,
                        "warn" or "warning" => LogLevel.Warning,
                        "error" => LogLevel.Error,
                        "critical" => LogLevel.Critical,
                        "none" => LogLevel.None,
                        _ => LogLevel.Warning
                    };
                    break;

                case "blaster":
                case "blasterpath":
                    if (!TryReadValue(args, ref i, rawArg, out string? blasterPath, out errorMessage))
                        return false;
                    options.BlasterCliPath = ExpandUserPath(blasterPath!);
                    break;

                case "fromfile":
                case "input":
                    if (!TryReadValue(args, ref i, rawArg, out string? inputFile, out errorMessage))
                        return false;
                    options.InputFiles.Add(ExpandUserPath(inputFile!));
                    break;

                case "saveraw":
                    if (!TryReadValue(args, ref i, rawArg, out string? saveRaw, out errorMessage))
                        return false;
                    options.SaveRawOutputPath = ExpandUserPath(saveRaw!);
                    break;

                case "db":
                case "database":
                    if (!TryReadValue(args, ref i, rawArg, out string? dbPath, out errorMessage))
                        return false;
                    options.DatabasePath = ExpandUserPath(dbPath!);
                    break;

                case "geoip":
                case "geoipdb":
                    if (!TryReadValue(args, ref i, rawArg, out string? geoPath, out errorMessage))
                        return false;
                    options.GeoIpMmdbPath = ExpandUserPath(geoPath!);
                    break;

                case "nogeoipapi":
                    options.UseGeoIpApiFallback = false;
                    break;

                case "markdown":
                case "report":
                    if (!TryReadValue(args, ref i, rawArg, out string? mdPath, out errorMessage))
                        return false;
                    options.MarkdownReportPath = ExpandUserPath(mdPath!);
                    break;

                case "json":
                    if (!TryReadValue(args, ref i, rawArg, out string? jsonPath, out errorMessage))
                        return false;
                    options.JsonReportPath = ExpandUserPath(jsonPath!);
                    break;

                default:
                    errorMessage = $"Unknown option: '{rawArg}'. Use --help for usage details.";
                    return false;
            }
        }

        // --- Phase 2: Apply defaults & environment variable fallbacks ---
        // Default to Left 4 Dead (500) and Left 4 Dead 2 (550) when --appids is omitted.
        if (options.AppIds.Count == 0)
        {
            options.AppIds.Add(500);
            options.AppIds.Add(550);
        }

        options.SteamWebApiKey ??= FirstNonEmptyEnv("BLASTER_STEAM_WEBAPI_KEY", "STEAM_WEBAPI_KEY");
        options.SteamUsername ??= FirstNonEmptyEnv("BLASTER_STEAM_USERNAME");
        options.SteamPassword ??= FirstNonEmptyEnv("BLASTER_STEAM_PASSWORD");

        if (options.MaxServersPerHost is null &&
            int.TryParse(Environment.GetEnvironmentVariable("BLASTER_MAX_SERVERS_PER_HOST"), NumberStyles.Integer, CultureInfo.InvariantCulture, out int envMps))
        {
            options.MaxServersPerHost = envMps;
        }

        // If --transport was omitted, automatically pick 'steam' when Steam credentials are provided without a Web API key
        if (!options.TransportExplicitlySet &&
            string.IsNullOrWhiteSpace(options.SteamWebApiKey) &&
            !string.IsNullOrWhiteSpace(options.SteamUsername) &&
            !string.IsNullOrWhiteSpace(options.SteamPassword))
        {
            options.Transport = "steam";
        }

        // --- Phase 3: Validate required plugin options, input files, & transport credentials ---
        if (string.IsNullOrWhiteSpace(options.PluginName))
        {
            errorMessage = "Required option -plugin is missing (e.g. -plugin \"[L4D1 & L4D2] Votekick (Co-op & Versus)\").";
            return false;
        }

        if (options.PluginVariableCvars.Count == 0 && string.IsNullOrWhiteSpace(options.PluginVersionCvar))
        {
            errorMessage = "At least -pluginvariable (recommended, e.g. -pluginvariable \"sm_votekick_use_banfile\") " +
                           "or -pluginversion must be provided.";
            return false;
        }

        // Offline -fromfile mode needs existing dump files on disk, whereas live scans require credentials matching --transport.
        if (options.InputFiles.Count > 0)
        {
            foreach (string file in options.InputFiles)
            {
                if (!File.Exists(file))
                {
                    errorMessage = $"Input file not found: '{file}'.";
                    return false;
                }
            }
        }
        else if (string.Equals(options.Transport, "web-api", StringComparison.OrdinalIgnoreCase))
        {
            if (string.IsNullOrWhiteSpace(options.SteamWebApiKey))
            {
                errorMessage = "Live queries with '--transport web-api' require --steam-webapi-key (or -apikey / BLASTER_STEAM_WEBAPI_KEY).";
                return false;
            }
        }
        else if (string.IsNullOrWhiteSpace(options.SteamUsername) || string.IsNullOrWhiteSpace(options.SteamPassword))
        {
            errorMessage = "Live queries with '--transport steam' require --steam-username and --steam-password " +
                           "(or BLASTER_STEAM_USERNAME / BLASTER_STEAM_PASSWORD).";
            return false;
        }

        if (!string.IsNullOrWhiteSpace(options.BlasterCliPath) && !File.Exists(options.BlasterCliPath))
        {
            errorMessage = $"Specified Blaster.CLI binary not found: '{options.BlasterCliPath}'.";
            return false;
        }

        options.DatabasePath = ExpandUserPath(options.DatabasePath);
        return true;
    }

    /// <summary>
    /// Expands a leading <c>~</c> or <c>~/</c> prefix to the current user's home directory
    /// (useful when paths are passed inside quotes or via cron/systemd arguments without shell expansion).
    /// </summary>
    public static string ExpandUserPath(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
            return path;

        string trimmed = path.Trim();
        if (trimmed == "~")
            return Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

        if (trimmed.StartsWith("~/", StringComparison.Ordinal) || trimmed.StartsWith("~\\", StringComparison.Ordinal))
        {
            string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            return Path.Combine(home, trimmed[2..]);
        }

        return trimmed;
    }

    /// <summary>
    /// Returns the first non-empty trimmed environment variable value among <paramref name="names"/>, or <c>null</c>.
    /// </summary>
    private static string? FirstNonEmptyEnv(params string[] names)
    {
        foreach (string name in names)
        {
            string? val = Environment.GetEnvironmentVariable(name);
            if (!string.IsNullOrWhiteSpace(val))
                return val.Trim();
        }
        return null;
    }

    /// <summary>
    /// Strips leading dashes as well as internal hyphens and underscores for flexible flag matching.
    /// </summary>
    private static string NormalizeFlag(string flag) =>
        flag.TrimStart('-')
            .Replace("-", string.Empty, StringComparison.Ordinal)
            .Replace("_", string.Empty, StringComparison.Ordinal)
            .ToLowerInvariant();

    /// <summary>
    /// Advances <paramref name="index"/> and reads the value token following <paramref name="optionName"/>.
    /// </summary>
    private static bool TryReadValue(string[] args, ref int index, string optionName, out string? value, out string? error)
    {
        if (index + 1 >= args.Length)
        {
            value = null;
            error = $"Missing value for option '{optionName}'.";
            return false;
        }

        index++;
        value = args[index];
        error = null;
        return true;
    }

    /// <summary>
    /// Writes formatted CLI usage examples and option descriptions to <c>stdout</c>.
    /// </summary>
    public static void PrintUsage()
    {
        Console.WriteLine("""
            SourcePluginStats - Track SourceMod & GoldSrc plugin adoption across Valve game servers

            Usage (Live scan using Blaster.CLI compatible arguments):
              ./SourcePluginStats \
                --appids 500 550 \
                --transport web-api \
                --steam-webapi-key <KEY> \
                -plugin "[L4D1 & L4D2] Votekick (Co-op & Versus)" \
                -pluginvariable "sm_votekick_use_banfile" \
                -pluginversion "l4d_votekick_version"

            Usage (Counter-Strike: Source / Team Fortress 2 / CS:GO Standalone):
              ./SourcePluginStats --appids 240 --steam-webapi-key <KEY> -plugin "My CS:S Plugin" -pluginvariable "sm_myplugin_enable"
              ./SourcePluginStats --appids 440 --include-fakeip --steam-webapi-key <KEY> -plugin "My TF2 Plugin" -pluginversion "sm_myplugin_version"
              ./SourcePluginStats --appids 4465480 --steam-webapi-key <KEY> -plugin "My CS:GO Plugin" -pluginvariable "sm_myplugin_mode"

            Usage (Offline import from existing blaster.net .srv / .json files):
              ./SourcePluginStats \
                -fromfile ~/l4d-12-2026.srv \
                -plugin "[L4D1 & L4D2] Votekick (Co-op & Versus)" \
                -pluginvariable "sm_votekick_use_banfile"

            Plugin Tracking Options:
              -plugin <NAME>               Display name & SQLite tracking key for the plugin (required)
              -pluginvariable <CVAR>       Unique public ConVar (FCVAR_NOTIFY) in A2S_RULES, e.g. "sm_votekick_use_banfile".
                                           The first variable acts as the primary detection key; additional variables
                                           (repeatable or comma-separated) are inspected on matched servers.
              -pluginversion <CVAR>        Optional public version ConVar in A2S_RULES, e.g. "l4d_votekick_version".
                                           Used as fallback detection key only when no -pluginvariable is specified.

            Blaster.CLI Compatible Query Options:
              --appids <IDS>               Valve application IDs to query, space- or comma-separated (default: 500 550)
              --transport <T>              Master-server transport: web-api or steam (default: web-api, or steam with credentials)
              --steam-webapi-key <K>       Steam Web API key (alias: -apikey; or env BLASTER_STEAM_WEBAPI_KEY / STEAM_WEBAPI_KEY)
              --steam-username <U>         Steam username for steam transport (or env BLASTER_STEAM_USERNAME)
              --steam-password <P>         Steam password for steam transport (or env BLASTER_STEAM_PASSWORD)
              --concurrency <N>            Max concurrent servers to query (default: 10)
              --include-fakeip             Include Valve SDR / FakeIP servers via QueryByFakeIP (recommended for TF2 / AppID 440)
              --max-servers-per-host <N>   Drop spam/redirect farm IPs hosting more than N servers (default: 100; 0 disables)
              --no-info                    Skip A2S_INFO queries (faster scan; preserves known server names from SQLite)
              --format <FORMAT>            Raw dump format when used with -saveraw: list, map, or lines (default: list)
              --log-level <LEVEL>          Logger verbosity on stderr: trace, debug, info, warn, error, critical (default: warn)

            Storage, GeoIP & Output Options:
              -fromfile <PATH>             Import existing blaster.net output file(s) (list, map, or lines; repeatable)
              -saveraw <PATH>              Also write raw blaster.net query output to <PATH> using --format
              -blaster <PATH>              Optional: invoke an external Blaster.CLI binary instead of in-process querying
              -db <PATH>                   SQLite history database path (default: ./source_plugin_stats.db)
              -geoip <PATH.mmdb>           Path to local MaxMind GeoLite2-City.mmdb or GeoLite2-Country.mmdb
              --no-geoip-api               Disable keyless HTTPS GeoIP fallback (ipwho.is) when no .mmdb file is present
              -markdown <PATH.md>          Write formatted Markdown report to file
              -json <PATH.json>            Write structured JSON report to file
              --help, -h                   Show this help message
            """);
    }
}
