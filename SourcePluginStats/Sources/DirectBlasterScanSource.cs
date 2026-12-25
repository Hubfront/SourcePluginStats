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

    public DirectBlasterScanSource(CliOptions options)
    {
        _options = options;
    }

    public string SourceDescription =>
        $"Blaster.CLI In-Process ({_options.Transport}, AppIDs: {string.Join(", ", _options.AppIds)}, Concurrency: {_options.Concurrency})";

    public async IAsyncEnumerable<BlasterServerEntry> ScanAsync(
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        MasterServerTransport transportMode = MasterServerTransports.Parse(_options.Transport);
        int maxPerHost = _options.MaxServersPerHost ?? ValveConstants.DefaultMaxServersPerHost;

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

        var querier = new CliServerQuerier(
            maxConcurrency: _options.Concurrency,
            transport: transportMode,
            steamUsername: _options.SteamUsername,
            steamPassword: _options.SteamPassword,
            webApiKey: _options.SteamWebApiKey,
            includeFakeIp: _options.IncludeFakeIp,
            loggerFactory: loggerFactory,
            maxServersPerHost: maxPerHost);

        List<QueryResult> results = await querier.QueryServersAsync(
            _options.AppIds.ToArray(),
            skipInfo: _options.SkipInfo,
            skipRules: false);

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

        foreach (QueryResult result in results)
        {
            cancellationToken.ThrowIfCancellationRequested();
            yield return MapQueryResult(result);
        }
    }

    private static BlasterServerEntry MapQueryResult(QueryResult result)
    {
        BlasterServerInfo? mappedInfo = null;

        if (result.Info is { } info)
        {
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
