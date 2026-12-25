// SPDX-License-Identifier: GPL-3.0-or-later

using System.Diagnostics;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text;
using Microsoft.Extensions.Logging;
using SourcePluginStats.Cli;
using SourcePluginStats.Models;

namespace SourcePluginStats.Sources;

/// <summary>
/// Optional subprocess adapter when -blaster /path/to/Blaster.CLI is explicitly requested.
/// Passes credentials via BLASTER_* environment variables so secrets do not appear in process arguments.
/// </summary>
public sealed class BlasterCliStreamSource : IServerScanSource
{
    private readonly CliOptions _options;
    private readonly string _executablePath;

    /// <summary>
    /// Creates a subprocess scan source wrapping an external <c>Blaster.CLI</c> executable.
    /// </summary>
    public BlasterCliStreamSource(CliOptions options)
    {
        _options = options;
        _executablePath = Path.GetFullPath(options.BlasterCliPath!);
    }

    /// <inheritdoc />
    public string SourceDescription =>
        $"Blaster.CLI Subprocess ({_options.Transport}, AppIDs: {string.Join(", ", _options.AppIds)})";

    /// <summary>
    /// Launches the external <c>Blaster.CLI</c> binary, forwards its <c>stderr</c> diagnostics,
    /// optionally mirrors raw <c>stdout</c> to disk when <c>-saveraw</c> is set, and streams parsed entries.
    /// </summary>
    public async IAsyncEnumerable<BlasterServerEntry> ScanAsync(
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        // --- Configure child process & pass-through CLI flags ---
        var psi = new ProcessStartInfo
        {
            FileName = _executablePath,
            WorkingDirectory = Path.GetDirectoryName(_executablePath) ?? Environment.CurrentDirectory,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            StandardErrorEncoding = Encoding.UTF8
        };

        psi.ArgumentList.Add("--appids");
        foreach (int appId in _options.AppIds)
            psi.ArgumentList.Add(appId.ToString(CultureInfo.InvariantCulture));

        // When archiving raw output, honor user-selected --format; otherwise stream compact JSON lines
        string streamFormat = !string.IsNullOrWhiteSpace(_options.SaveRawOutputPath)
            ? _options.Format
            : "lines";

        psi.ArgumentList.Add("--format");
        psi.ArgumentList.Add(streamFormat);

        psi.ArgumentList.Add("--transport");
        psi.ArgumentList.Add(_options.Transport);

        psi.ArgumentList.Add("--concurrency");
        psi.ArgumentList.Add(_options.Concurrency.ToString(CultureInfo.InvariantCulture));

        psi.ArgumentList.Add("--log-level");
        psi.ArgumentList.Add(MapLogLevelArg(_options.LogLevel));

        if (_options.SkipInfo)
            psi.ArgumentList.Add("--no-info");

        if (_options.IncludeFakeIp)
            psi.ArgumentList.Add("--include-fakeip");

        if (_options.MaxServersPerHost is { } mps)
        {
            psi.ArgumentList.Add("--max-servers-per-host");
            psi.ArgumentList.Add(mps.ToString(CultureInfo.InvariantCulture));
        }

        // Inject Steam credentials via environment variables rather than CLI arguments
        // so secrets remain hidden from `ps aux` / `/proc/<pid>/cmdline` on multi-user hosts.
        if (!string.IsNullOrWhiteSpace(_options.SteamWebApiKey))
            psi.Environment["BLASTER_STEAM_WEBAPI_KEY"] = _options.SteamWebApiKey;

        if (!string.IsNullOrWhiteSpace(_options.SteamUsername))
            psi.Environment["BLASTER_STEAM_USERNAME"] = _options.SteamUsername;

        if (!string.IsNullOrWhiteSpace(_options.SteamPassword))
            psi.Environment["BLASTER_STEAM_PASSWORD"] = _options.SteamPassword;

        // --- Start process & drain stderr asynchronously ---
        using var process = new Process { StartInfo = psi };
        if (!process.Start())
            throw new InvalidOperationException($"Failed to start process: {_executablePath}");

        // Drain stderr concurrently to avoid OS pipe deadlocks while retaining the first 50 lines
        // for diagnostic reporting if Blaster.CLI exits with a non-zero status code.
        var stderrLines = new List<string>();
        Task stderrReaderTask = Task.Run(async () =>
        {
            while (await process.StandardError.ReadLineAsync(cancellationToken) is { } line)
            {
                if (string.IsNullOrWhiteSpace(line))
                    continue;

                lock (stderrLines)
                {
                    if (stderrLines.Count < 50)
                        stderrLines.Add(line);
                }
                await Console.Error.WriteLineAsync($"[Blaster.CLI] {line}");
            }
        }, cancellationToken);

        FileStream? rawArchiveStream = null;
        Stream? readStream = null;

        try
        {
            // --- Stream & optionally tee raw JSON output ---
            Stream stdoutStream = process.StandardOutput.BaseStream;
            if (!string.IsNullOrWhiteSpace(_options.SaveRawOutputPath))
            {
                string? dir = Path.GetDirectoryName(Path.GetFullPath(_options.SaveRawOutputPath));
                if (!string.IsNullOrEmpty(dir))
                    Directory.CreateDirectory(dir);

                rawArchiveStream = new FileStream(
                    _options.SaveRawOutputPath,
                    FileMode.Create,
                    FileAccess.Write,
                    FileShare.Read,
                    bufferSize: 65536,
                    useAsync: true);

                readStream = new TeeReadStream(stdoutStream, rawArchiveStream);
            }
            else
            {
                readStream = stdoutStream;
            }

            await foreach (BlasterServerEntry entry in JsonStreamHelper.StreamEntriesAsync(readStream, cancellationToken))
            {
                yield return entry;
            }

            await process.WaitForExitAsync(cancellationToken);
            await stderrReaderTask;

            if (process.ExitCode != 0)
            {
                string errSummary;
                lock (stderrLines)
                {
                    errSummary = stderrLines.Count > 0
                        ? string.Join(Environment.NewLine, stderrLines)
                        : "(no stderr output)";
                }

                throw new InvalidOperationException(
                    $"Blaster.CLI exited with code {process.ExitCode}:{Environment.NewLine}{errSummary}");
            }
        }
        finally
        {
            // Flush any raw archive stream and ensure the child process tree is terminated on cancellation.
            if (readStream is TeeReadStream tee)
                await tee.DisposeAsync();
            else if (rawArchiveStream is not null)
                await rawArchiveStream.DisposeAsync();

            if (!process.HasExited)
            {
                try { process.Kill(entireProcessTree: true); } catch { }
            }

            try { await stderrReaderTask; } catch { }
        }
    }

    /// <summary>
    /// Converts a .NET <see cref="LogLevel"/> into the CLI token expected by <c>Blaster.CLI --log-level</c>.
    /// </summary>
    private static string MapLogLevelArg(LogLevel level) => level switch
    {
        LogLevel.Trace => "trace",
        LogLevel.Debug => "debug",
        LogLevel.Information => "info",
        LogLevel.Warning => "warn",
        LogLevel.Error => "error",
        LogLevel.Critical or LogLevel.None => "critical",
        _ => "warn"
    };
}
