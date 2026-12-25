// SPDX-License-Identifier: GPL-3.0-or-later

using System.Runtime.CompilerServices;
using SourcePluginStats.Models;

namespace SourcePluginStats.Sources;

/// <summary>
/// Streams existing blaster.net dump files (.srv / .json) in list, map, or lines format.
/// </summary>
public sealed class JsonFileScanSource : IServerScanSource
{
    private readonly IReadOnlyList<string> _filePaths;
    private readonly HashSet<int>? _appIdFilter;

    /// <summary>
    /// Initializes an offline file-import scan source over one or more <c>blaster.net</c> dump files.
    /// </summary>
    /// <param name="filePaths">Paths to <c>.srv</c> or <c>.json</c> dump files to evaluate sequentially.</param>
    /// <param name="explicitAppIdFilter">
    /// Optional AppID whitelist applied only when <c>--appids</c> was explicitly specified alongside <c>-fromfile</c>.
    /// </param>
    public JsonFileScanSource(IReadOnlyList<string> filePaths, IReadOnlyCollection<int>? explicitAppIdFilter = null)
    {
        _filePaths = filePaths;
        if (explicitAppIdFilter is { Count: > 0 })
            _appIdFilter = explicitAppIdFilter.ToHashSet();
    }

    /// <inheritdoc />
    public string SourceDescription =>
        _appIdFilter is null
            ? $"File Import ({string.Join(", ", _filePaths.Select(Path.GetFileName))})"
            : $"File Import ({string.Join(", ", _filePaths.Select(Path.GetFileName))}; AppIDs: {string.Join(", ", _appIdFilter)})";

    /// <summary>
    /// Streams server entries sequentially from all configured dump files with constant memory usage.
    /// </summary>
    public async IAsyncEnumerable<BlasterServerEntry> ScanAsync(
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        foreach (string path in _filePaths)
        {
            // Use a 64 KiB async read buffer so multi-hundred-megabyte raw dumps stream smoothly.
            await using var fs = new FileStream(
                path,
                FileMode.Open,
                FileAccess.Read,
                FileShare.Read,
                bufferSize: 65536,
                useAsync: true);

            await foreach (BlasterServerEntry entry in JsonStreamHelper.StreamEntriesAsync(fs, cancellationToken))
            {
                // When --appids was explicitly supplied with -fromfile, filter multi-game dumps down to
                // those AppIDs while still passing through global error records (effectiveAppId == 0).
                if (_appIdFilter is not null)
                {
                    int effectiveAppId = (entry.Info?.AppId is > 0 ? entry.Info.AppId.Value : entry.AppId) ?? 0;
                    if (effectiveAppId > 0 && !_appIdFilter.Contains(effectiveAppId))
                        continue;
                }

                yield return entry;
            }
        }
    }
}
