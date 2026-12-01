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
        using var payload = new MemoryStream();
        await source.CopyToAsync(payload, cancellationToken);
        payload.Position = 0;

        var options = new JsonSerializerOptions { PropertyNameCaseInsensitive = true };
        T? result = default;

        try
        {
            payload.Position = 0;
            using var zip = new ZipArchive(payload, ZipArchiveMode.Read, leaveOpen: true);
            var entry = zip.Entries.FirstOrDefault(item =>
                            item.FullName.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
                        ?? zip.Entries.FirstOrDefault();
            if (entry != null)
            {
                await using var entryStream = entry.Open();
                result = await JsonSerializer.DeserializeAsync<T>(entryStream, options, cancellationToken);
            }
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (InvalidDataException)
        {
        }
        catch (Exception)
        {
        }

        if (result != null)
            return result;

        try
        {
            payload.Position = 0;
            using var gzip = new GZipStream(payload, CompressionMode.Decompress, leaveOpen: true);
            using var decompressed = new MemoryStream();
            await gzip.CopyToAsync(decompressed, cancellationToken);
            decompressed.Position = 0;
            result = await JsonSerializer.DeserializeAsync<T>(decompressed, options, cancellationToken);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (InvalidDataException)
        {
        }
        catch (Exception)
        {
        }

        if (result != null)
            return result;

        payload.Position = 0;
        return await JsonSerializer.DeserializeAsync<T>(payload, options, cancellationToken);
    }
}
