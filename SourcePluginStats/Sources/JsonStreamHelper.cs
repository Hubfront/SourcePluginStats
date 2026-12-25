// SPDX-License-Identifier: GPL-3.0-or-later

using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using SourcePluginStats.Models;

namespace SourcePluginStats.Sources;

/// <summary>
/// Auto-detects and streams all three <c>Blaster.CLI</c> JSON output formats (<c>list</c>, <c>lines</c>, and <c>map</c>)
/// over forward-only streams such as subprocess <c>stdout</c> pipes or large dump files.
/// </summary>
public static class JsonStreamHelper
{
    /// <summary>
    /// Shared permissive JSON serializer settings supporting trailing commas and comments in manually edited dumps.
    /// </summary>
    public static readonly JsonSerializerOptions SerializerOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        AllowTrailingCommas = true,
        ReadCommentHandling = JsonCommentHandling.Skip
    };

    /// <summary>
    /// Streams all three Blaster.CLI output formats:
    /// - "list"  (JSON array: [ {...}, {...} ])
    /// - "lines" (JSONL / NDJSON: one compact JSON object per line)
    /// - "map"   (JSON object keyed by endpoint: { "ip:port": {...} })
    /// </summary>
    public static async IAsyncEnumerable<BlasterServerEntry> StreamEntriesAsync(
        Stream rawStream,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        // Inspect the first structural JSON token ('[' or '{') without losing it from the forward-only stream.
        (byte firstToken, Stream alignedStream) = await PeekFirstJsonTokenAsync(rawStream, cancellationToken);

        // Empty or whitespace-only stream.
        if (firstToken == 0)
            yield break;

        // --- Format 1: "--format list" (top-level JSON array) ---
        // DeserializeAsyncEnumerable yields elements incrementally without loading the entire array into memory.
        if (firstToken == (byte)'[')
        {
            IAsyncEnumerable<BlasterServerEntry?> items =
                JsonSerializer.DeserializeAsyncEnumerable<BlasterServerEntry>(
                    alignedStream,
                    SerializerOptions,
                    cancellationToken);

            await foreach (BlasterServerEntry? entry in items.WithCancellation(cancellationToken))
            {
                if (entry is not null)
                    yield return entry;
            }
            yield break;
        }

        // --- Formats 2 & 3: Both "--format lines" (NDJSON) and "--format map" begin with '{' ---
        if (firstToken == (byte)'{')
        {
            // Read strictly up to the first newline without over-buffering from alignedStream
            byte[] firstLineBytes = await ReadSingleLineBytesAsync(alignedStream, cancellationToken);
            string firstLineTrimmed = Encoding.UTF8.GetString(firstLineBytes).Trim();

            // If line 1 is already a self-contained BlasterServerEntry object, the stream is NDJSON ("lines").
            if (TryParseJsonLineEntry(firstLineTrimmed, out BlasterServerEntry? firstLineEntry) && firstLineEntry is not null)
            {
                yield return firstLineEntry;

                using var reader = new StreamReader(
                    alignedStream,
                    Encoding.UTF8,
                    detectEncodingFromByteOrderMarks: false,
                    bufferSize: 65536,
                    leaveOpen: true);

                while (await reader.ReadLineAsync(cancellationToken) is { } line)
                {
                    string trimmed = line.Trim();
                    if (trimmed.Length == 0)
                        continue;

                    BlasterServerEntry? entry = JsonSerializer.Deserialize<BlasterServerEntry>(trimmed, SerializerOptions);
                    if (entry is not null)
                        yield return entry;
                }
                yield break;
            }

            // Otherwise it is Blaster.CLI "--format map" ({ "ip:port": { ... } })
            // Stitch the consumed first line back onto the remaining stream so the full dictionary can be parsed.
            var fullMapStream = new ConcatReadStream(new MemoryStream(firstLineBytes, writable: false), alignedStream);
            Dictionary<string, BlasterServerEntry?>? map =
                await JsonSerializer.DeserializeAsync<Dictionary<string, BlasterServerEntry?>>(
                    fullMapStream,
                    SerializerOptions,
                    cancellationToken);

            if (map is not null)
            {
                foreach (var (key, entry) in map)
                {
                    if (entry is null)
                        continue;

                    // In "--format map", the endpoint key often serves as the server identifier when the inner
                    // object omits a duplicate "server" field; preserve synthetic "error_*" keys as endpoint-less errors.
                    if (string.IsNullOrWhiteSpace(entry.Server) && !key.StartsWith("error_", StringComparison.OrdinalIgnoreCase))
                    {
                        entry.Server = key;
                    }
                    yield return entry;
                }
            }
            yield break;
        }

        throw new InvalidDataException($"Unexpected JSON start token: '{(char)firstToken}'.");
    }

    /// <summary>
    /// Tests whether a single text line represents a complete NDJSON <see cref="BlasterServerEntry"/> object
    /// rather than the opening line of a multi-line <c>map</c> document.
    /// </summary>
    private static bool TryParseJsonLineEntry(string trimmedLine, out BlasterServerEntry? entry)
    {
        entry = null;
        if (trimmedLine.Length <= 2 || !trimmedLine.StartsWith('{') || !trimmedLine.EndsWith('}'))
            return false;

        try
        {
            BlasterServerEntry? candidate = JsonSerializer.Deserialize<BlasterServerEntry>(trimmedLine, SerializerOptions);
            if (candidate is { HasAnyPopulatedField: true })
            {
                entry = candidate;
                return true;
            }
        }
        catch (JsonException)
        {
            // Incomplete multi-line object -> handled by map parser
        }

        return false;
    }

    /// <summary>
    /// Reads bytes one by one up to and including the first <c>\n</c> without pre-buffering subsequent bytes.
    /// Runs at most once per stream when disambiguating <c>lines</c> from <c>map</c> format.
    /// </summary>
    private static async Task<byte[]> ReadSingleLineBytesAsync(Stream source, CancellationToken ct)
    {
        using var ms = new MemoryStream(512);
        byte[] one = new byte[1];

        while (true)
        {
            int read = await source.ReadAsync(one.AsMemory(0, 1), ct);
            if (read == 0)
                break;

            ms.WriteByte(one[0]);
            if (one[0] == (byte)'\n')
                break;
        }

        return ms.ToArray();
    }

    /// <summary>
    /// Advances past any UTF-8 BOM, leading whitespace, or non-JSON diagnostic preamble lines until the first
    /// <c>[</c> or <c>{</c> byte is reached, returning a stream with that opening token still intact.
    /// </summary>
    private static async Task<(byte FirstToken, Stream AlignedStream)> PeekFirstJsonTokenAsync(Stream source, CancellationToken ct)
    {
        byte[] probe = new byte[1];
        var skippedText = new List<byte>();

        while (true)
        {
            int read = await source.ReadAsync(probe.AsMemory(0, 1), ct);
            if (read == 0)
            {
                string preview = Encoding.UTF8.GetString(skippedText.ToArray()).Trim();
                if (string.IsNullOrEmpty(preview))
                    return (0, Stream.Null);

                throw new InvalidDataException($"No valid JSON payload received. Output before EOF: {preview}");
            }

            byte b = probe[0];

            // Ignore leading UTF-8 BOM bytes (0xEF 0xBB 0xBF) and leading whitespace before any skipped text.
            if (skippedText.Count == 0 && (b == 0xEF || b == 0xBB || b == 0xBF || char.IsWhiteSpace((char)b)))
                continue;

            if (b is (byte)'[' or (byte)'{')
                return (b, new PrependByteStream(b, source));

            // Discard unexpected non-JSON banner/log lines on stdout up to the next newline,
            // keeping up to 4 KiB for a clear error preview if no JSON payload follows at all.
            skippedText.Add(b);
            while (b != (byte)'\n')
            {
                read = await source.ReadAsync(probe.AsMemory(0, 1), ct);
                if (read == 0)
                    break;
                b = probe[0];
                if (skippedText.Count < 4096)
                    skippedText.Add(b);
            }
        }
    }

    /// <summary>
    /// Lightweight forward-only wrapper that yields a single peeked byte before delegating to the inner stream.
    /// </summary>
    private sealed class PrependByteStream : Stream
    {
        private readonly byte _firstByte;
        private readonly Stream _inner;
        private bool _firstConsumed;

        public PrependByteStream(byte firstByte, Stream inner)
        {
            _firstByte = firstByte;
            _inner = inner;
        }

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        public override int Read(byte[] buffer, int offset, int count)
        {
            if (count <= 0)
                return 0;

            if (!_firstConsumed)
            {
                buffer[offset] = _firstByte;
                _firstConsumed = true;
                return 1;
            }
            return _inner.Read(buffer, offset, count);
        }

        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            if (buffer.Length == 0)
                return ValueTask.FromResult(0);

            if (!_firstConsumed)
            {
                buffer.Span[0] = _firstByte;
                _firstConsumed = true;
                return ValueTask.FromResult(1);
            }
            return _inner.ReadAsync(buffer, cancellationToken);
        }

        public override void Flush() => _inner.Flush();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    /// <summary>
    /// Forward-only read stream that drains <paramref name="first"/> completely before reading from <paramref name="second"/>.
    /// Used to replay the probed first line when falling back from NDJSON detection to <c>map</c> deserialization.
    /// </summary>
    private sealed class ConcatReadStream : Stream
    {
        private readonly Stream _first;
        private readonly Stream _second;
        private bool _firstExhausted;

        public ConcatReadStream(Stream first, Stream second)
        {
            _first = first;
            _second = second;
        }

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        public override int Read(byte[] buffer, int offset, int count)
        {
            if (!_firstExhausted)
            {
                int r = _first.Read(buffer, offset, count);
                if (r > 0)
                    return r;
                _firstExhausted = true;
            }
            return _second.Read(buffer, offset, count);
        }

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            if (!_firstExhausted)
            {
                int r = await _first.ReadAsync(buffer, cancellationToken);
                if (r > 0)
                    return r;
                _firstExhausted = true;
            }
            return await _second.ReadAsync(buffer, cancellationToken);
        }

        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}

/// <summary>
/// Pass-through read stream that mirrors every chunk read from <c>source</c> into a secondary <c>sink</c> stream.
/// Enables <c>-saveraw</c> archiving simultaneously while streaming subprocess output through the JSON parser.
/// </summary>
public sealed class TeeReadStream : Stream
{
    private readonly Stream _source;
    private readonly Stream _sink;

    public TeeReadStream(Stream source, Stream sink)
    {
        _source = source;
        _sink = sink;
    }

    public override bool CanRead => true;
    public override bool CanSeek => false;
    public override bool CanWrite => false;
    public override long Length => throw new NotSupportedException();
    public override long Position
    {
        get => throw new NotSupportedException();
        set => throw new NotSupportedException();
    }

    public override int Read(byte[] buffer, int offset, int count)
    {
        int read = _source.Read(buffer, offset, count);
        if (read > 0)
            _sink.Write(buffer, offset, read);
        return read;
    }

    public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
    {
        int read = await _source.ReadAsync(buffer, cancellationToken);
        if (read > 0)
            await _sink.WriteAsync(buffer[..read], cancellationToken);
        return read;
    }

    public override void Flush() => _sink.Flush();
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

    public override async ValueTask DisposeAsync()
    {
        await _sink.FlushAsync();
        await _sink.DisposeAsync();
        await base.DisposeAsync();
    }
}
