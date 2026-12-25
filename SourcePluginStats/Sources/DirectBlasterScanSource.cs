// SPDX-License-Identifier: GPL-3.0-or-later

using System.Runtime.CompilerServices;
using Blaster.CLI;
using Blaster.Valve;
using Microsoft.Extensions.Logging;
using SourcePluginStats.Cli;
using SourcePluginStats.Models;

namespace SourcePluginStats.Sources;

/// <summary>
/// Invokes Blaster.CLI.CliServerQuerier directly in-process via ProjectReference.
/// Eliminates subprocess overhead and avoids writing intermediate .srv files unless -saveraw is requested.
/// </summary>
public sealed class DirectBlasterScanSource : IServerScanSource
{
    private readonly CliOptions _options;

    /// <summary>
    /// Creates an in-process <c>Blaster.CLI</c> scan source configured from parsed CLI options.
    /// </summary>
    public DirectBlasterScanSource(CliOptions options)
    {
        _options = options;
    }

    /// <inheritdoc />
    public string SourceDescription =>
        $"Blaster.CLI In-Process ({_options.Transport}, AppIDs: {string.Join(", ", _options.AppIds)}, Concurrency: {_options.Concurrency})";

    /// <summary>
    /// Queries Valve's Master Server and game servers directly in memory, optionally writes a raw
    /// <c>Blaster.CLI</c>-compatible dump when <c>-saveraw</c> is set, and yields unified scan entries.
    /// </summary>
    public async IAsyncEnumerable<BlasterServerEntry> ScanAsync(
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        MasterServerTransport transportMode = MasterServerTransports.Parse(_options.Transport);
        int maxPerHost = _options.MaxServersPerHost ?? ValveConstants.DefaultMaxServersPerHost;

        // Route all Blaster internal logs to stderr so stdout stays clean for report piping/redirection.
        using ILoggerFactory loggerFactory = LoggerFactory.Create(builder =>
        {
            builder.SetMinimumLevel(_options.LogLevel)
                   .AddConsole(o => o.LogToStandardErrorThreshold = LogLevel.Trace)
                   .AddSimpleConsole(o =>
                   {
                       o.SingleLine = true;
                       o.TimestampFormat = "HH:mm:ss ";
                   });
        });

        // --- Execute Master Server discovery & concurrent UDP A2S queries ---
        var querier = new CliServerQuerier(
            maxConcurrency: _options.Concurrency,
            transport: transportMode,
            steamUsername: _options.SteamUsername,
            steamPassword: _options.SteamPassword,
            webApiKey: _options.SteamWebApiKey,
            includeFakeIp: _options.IncludeFakeIp,
            loggerFactory: loggerFactory,
            maxServersPerHost: maxPerHost);

        // skipRules is forced to false because plugin detection always inspects A2S_RULES payloads.
        List<QueryResult> results = await querier.QueryServersAsync(
            _options.AppIds.ToArray(),
            skipInfo: _options.SkipInfo,
            skipRules: false);

        // --- Optional raw dump archiving (-saveraw) ---
        // Uses Blaster.CLI's native OutputFormatter so saved files can be re-imported identically via -fromfile.
        if (!string.IsNullOrWhiteSpace(_options.SaveRawOutputPath))
        {
            string fullRawPath = Path.GetFullPath(_options.SaveRawOutputPath);
            string? dir = Path.GetDirectoryName(fullRawPath);
            if (!string.IsNullOrEmpty(dir))
                Directory.CreateDirectory(dir);

            using var rawStream = new FileStream(
                fullRawPath,
                FileMode.Create,
                FileAccess.Write,
                FileShare.Read,
                bufferSize: 65536,
                useAsync: false);

            var formatter = new OutputFormatter();
            formatter.Write(results, _options.Format, rawStream);
        }

        // --- Yield normalized entries to the analysis pipeline ---
        foreach (QueryResult result in results)
        {
            cancellationToken.ThrowIfCancellationRequested();
            yield return MapQueryResult(result);
        }
    }

    /// <summary>
    /// Maps an in-memory <c>Blaster.CLI</c> <see cref="QueryResult"/> to <see cref="BlasterServerEntry"/>,
    /// normalizing A2S enum values to the single-character codes used in JSON dumps.
    /// </summary>
    private static BlasterServerEntry MapQueryResult(QueryResult result)
    {
        BlasterServerInfo? mappedInfo = null;

        if (result.Info is { } info)
        {
            // Prefer the 32-bit Extra Data Flag (EDF) AppID over the legacy 16-bit A2S_INFO field
            // because newer Source titles (e.g. AppIDs > 65535) truncate in the 16-bit header field.
            int extAppId = (int)(info.Ext?.AppId ?? AppId.Unknown);

            mappedInfo = new BlasterServerInfo
            {
                Protocol = info.Protocol,
                Name = info.Name,
                Map = info.MapName,
                Folder = info.Folder,
                Game = info.Game,
                AppId = extAppId > 0 ? extAppId : result.AppId,
                Players = info.Players,
                MaxPlayers = info.MaxPlayers,
                Bots = info.Bots,
                Type = info.Type switch
                {
                    ServerType.Dedicated => "d",
                    ServerType.Listen => "l",
                    ServerType.HLTV => "p",
                    _ => "u"
                },
                Os = info.OS switch
                {
                    ServerOS.Linux => "l",
                    ServerOS.Windows => "w",
                    _ => "u"
                },
                Visibility = info.Visibility,
                Vac = info.Vac,
                Version = info.Ext?.GameVersion
            };
        }

        return new BlasterServerEntry
        {
            Server = result.Server,
            AppId = result.AppId,
            Info = mappedInfo,
            InfoError = result.InfoError,
            RulesError = result.RulesError,
            Error = result.Error,
            RulesCount = result.Rules?.Count,
            Rules = result.Rules
        };
    }
}
