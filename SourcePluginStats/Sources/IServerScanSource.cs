// SPDX-License-Identifier: GPL-3.0-or-later

using SourcePluginStats.Models;

namespace SourcePluginStats.Sources;

public interface IServerScanSource
{
    string SourceDescription { get; }

    IAsyncEnumerable<BlasterServerEntry> ScanAsync(CancellationToken cancellationToken = default);
}
