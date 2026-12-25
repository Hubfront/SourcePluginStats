// SPDX-License-Identifier: GPL-3.0-or-later

using SourcePluginStats.Models;

namespace SourcePluginStats.Sources;

/// <summary>
/// Common streaming abstraction over live in-process <c>Blaster.CLI</c> scans,
/// external <c>Blaster.CLI</c> subprocess streams, and offline <c>.srv</c>/<c>.json</c> dump imports.
/// </summary>
public interface IServerScanSource
{
    /// <summary>
    /// Human-readable description of the scan source recorded in reports and SQLite run history.
    /// </summary>
    string SourceDescription { get; }

    /// <summary>
    /// Asynchronously yields server query records as they are produced or read.
    /// </summary>
    /// <param name="cancellationToken">Token used to abort an active scan gracefully.</param>
    IAsyncEnumerable<BlasterServerEntry> ScanAsync(CancellationToken cancellationToken = default);
}
