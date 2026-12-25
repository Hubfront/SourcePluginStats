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

    public JsonFileScanSource(IReadOnlyList<string> filePaths, IReadOnlyCollection<int>? explicitAppIdFilter = null)
    {
        _filePaths = filePaths;
        if (explicitAppIdFilter is { Count: > 0 })
            _appIdFilter = explicitAppIdFilter.ToHashSet();
    }

    public string SourceDescription =>
        _appIdFilter is null
            ? $"File Import ({string.Join(", ", _filePaths.Select(Path.GetFileName))})"
            : $"File Import ({string.Join(", ", _filePaths.Select(Path.GetFileName))}; AppIDs: {string.Join(", ", _appIdFilter)})";

    public async IAsyncEnumerable<BlasterServerEntry> ScanAsync(
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        foreach (string path in _filePaths)
        {
            await using var fs = new FileStream(
                path,
                FileMode.Open,
                FileAccess.Read,
                FileShare.Read,
                bufferSize: 65536,
                useAsync: true);

            await foreach (BlasterServerEntry entry in JsonStreamHelper.StreamEntriesAsync(fs, cancellationToken))
            {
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
