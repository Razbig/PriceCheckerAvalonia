using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace PriceCheckerAvalonia.Core.Services;

public static class GzipJsonReader
{
    public static async Task<T?> DeserializeAsync<T>(Stream source, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(source);

        var prefix = new byte[4];
        var prefixLength = 0;
        while (prefixLength < prefix.Length)
        {
            var read = await source.ReadAsync(prefix.AsMemory(prefixLength), cancellationToken);
            if (read == 0)
                break;
            prefixLength += read;
        }

        var options = new JsonSerializerOptions { PropertyNameCaseInsensitive = true };
        if (IsZipArchive(prefix, prefixLength))
            return await DeserializeZipAsync<T>(source, prefix, prefixLength, options, cancellationToken);

        using var replayStream = new PrefixStream(prefix, prefixLength, source);
        if (prefixLength >= 2 && prefix[0] == 0x1f && prefix[1] == 0x8b)
        {
            using var gzip = new GZipStream(replayStream, CompressionMode.Decompress, leaveOpen: true);
            return await JsonSerializer.DeserializeAsync<T>(gzip, options, cancellationToken);
        }

        return await JsonSerializer.DeserializeAsync<T>(replayStream, options, cancellationToken);
    }

    private static bool IsZipArchive(byte[] prefix, int length)
        => length >= 4 && prefix[0] == (byte)'P' && prefix[1] == (byte)'K' &&
           ((prefix[2] == 3 && prefix[3] == 4) ||
            (prefix[2] == 5 && prefix[3] == 6) ||
            (prefix[2] == 7 && prefix[3] == 8));

    private static async Task<T?> DeserializeZipAsync<T>(
        Stream source,
        byte[] prefix,
        int prefixLength,
        JsonSerializerOptions options,
        CancellationToken cancellationToken)
    {
        var temporaryPath = Path.Combine(Path.GetTempPath(), $"PriceChecker-{Guid.NewGuid():N}.zip");
        try
        {
            await using (var archiveFile = new FileStream(
                temporaryPath,
                FileMode.CreateNew,
                FileAccess.ReadWrite,
                FileShare.None,
                81920,
                FileOptions.Asynchronous | FileOptions.SequentialScan))
            {
                await archiveFile.WriteAsync(prefix.AsMemory(0, prefixLength), cancellationToken);
                await source.CopyToAsync(archiveFile, 81920, cancellationToken);
                archiveFile.Position = 0;

                using var archive = new ZipArchive(archiveFile, ZipArchiveMode.Read, leaveOpen: true);
                var entry = archive.Entries.FirstOrDefault(item =>
                                item.FullName.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
                            ?? archive.Entries.FirstOrDefault();
                if (entry == null)
                    return default;

                await using var entryStream = entry.Open();
                return await JsonSerializer.DeserializeAsync<T>(entryStream, options, cancellationToken);
            }
        }
        finally
        {
            try
            {
                File.Delete(temporaryPath);
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
        }
    }

    private sealed class PrefixStream : Stream
    {
        private readonly byte[] _prefix;
        private readonly int _prefixLength;
        private readonly Stream _source;
        private int _prefixPosition;

        public PrefixStream(byte[] prefix, int prefixLength, Stream source)
        {
            _prefix = prefix;
            _prefixLength = prefixLength;
            _source = source;
        }

        public override bool CanRead => _source.CanRead;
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
            var prefixCount = Math.Min(count, _prefixLength - _prefixPosition);
            if (prefixCount > 0)
            {
                Array.Copy(_prefix, _prefixPosition, buffer, offset, prefixCount);
                _prefixPosition += prefixCount;
            }

            return prefixCount == count
                ? prefixCount
                : prefixCount + _source.Read(buffer, offset + prefixCount, count - prefixCount);
        }

        public override async ValueTask<int> ReadAsync(
            Memory<byte> buffer,
            CancellationToken cancellationToken = default)
        {
            var prefixCount = Math.Min(buffer.Length, _prefixLength - _prefixPosition);
            if (prefixCount > 0)
            {
                _prefix.AsMemory(_prefixPosition, prefixCount).CopyTo(buffer);
                _prefixPosition += prefixCount;
            }

            return prefixCount == buffer.Length
                ? prefixCount
                : prefixCount + await _source.ReadAsync(buffer[prefixCount..], cancellationToken);
        }

        public override void Flush() => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
