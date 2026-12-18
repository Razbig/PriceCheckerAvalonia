using Avalonia.Media.Imaging;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace PriceCheckerAvalonia.Services;

internal static class ThumbnailCacheService
{
    private static readonly Lazy<HttpClient> HttpClient =
        new(() => new HttpClient { Timeout = TimeSpan.FromSeconds(8) });
    private static readonly ConcurrentDictionary<string, Lazy<Task<string?>>> Downloads = new();

    public static async Task<Bitmap?> LoadAsync(
        string sourcePath,
        int decodeWidth,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (string.IsNullOrWhiteSpace(sourcePath))
            return null;

        var localPath = Uri.TryCreate(sourcePath, UriKind.Absolute, out var sourceUri) && sourceUri.IsFile
            ? sourceUri.LocalPath
            : sourcePath;

        if (File.Exists(localPath))
            return await DecodeAsync(localPath, decodeWidth);

        if (!Uri.TryCreate(sourcePath, UriKind.Absolute, out sourceUri) ||
            (sourceUri.Scheme != Uri.UriSchemeHttp && sourceUri.Scheme != Uri.UriSchemeHttps))
            return null;

        var cachePath = GetCachePath(sourceUri);
        if (File.Exists(cachePath))
        {
            try
            {
                return await DecodeAsync(cachePath, decodeWidth);
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[Thumbnail] Cached image could not be decoded: {cachePath}. {ex}");
                try
                {
                    File.Delete(cachePath);
                }
                catch (IOException deleteException)
                {
                    Debug.WriteLine($"[Thumbnail] Could not remove invalid cache file: {deleteException}");
                }
                catch (UnauthorizedAccessException deleteException)
                {
                    Debug.WriteLine($"[Thumbnail] Could not remove invalid cache file: {deleteException}");
                }
            }
        }

        var downloadedPath = await DownloadAndCacheAsync(sourceUri, cachePath);
        cancellationToken.ThrowIfCancellationRequested();
        if (downloadedPath == null)
            return null;

        try
        {
            return await DecodeAsync(downloadedPath, decodeWidth);
        }
        catch
        {
            try
            {
                File.Delete(downloadedPath);
            }
            catch (IOException ex)
            {
                Debug.WriteLine($"[Thumbnail] Could not remove invalid download: {ex}");
            }
            catch (UnauthorizedAccessException ex)
            {
                Debug.WriteLine($"[Thumbnail] Could not remove invalid download: {ex}");
            }

            throw;
        }
    }

    private static async Task<Bitmap> DecodeAsync(string path, int width)
    {
        await using var stream = File.OpenRead(path);
        return Bitmap.DecodeToWidth(stream, width);
    }

    private static string GetCachePath(Uri uri)
    {
        var key = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(uri.AbsoluteUri)));
        return Path.Combine(MediaStoragePaths.GetThumbnailCacheFolder(), $"{key}.cache");
    }

    private static async Task<string?> DownloadAndCacheAsync(Uri uri, string cachePath)
    {
        var key = uri.AbsoluteUri;
        var download = Downloads.GetOrAdd(
            key,
            _ => new Lazy<Task<string?>>(() => DownloadAsync(uri, cachePath)));

        try
        {
            return await download.Value;
        }
        finally
        {
            ((ICollection<KeyValuePair<string, Lazy<Task<string?>>>>)Downloads)
                .Remove(new KeyValuePair<string, Lazy<Task<string?>>>(key, download));
        }
    }

    private static async Task<string?> DownloadAsync(Uri uri, string cachePath)
    {
        var temporaryPath = $"{cachePath}.{Guid.NewGuid():N}.tmp";
        try
        {
            using var response = await HttpClient.Value.GetAsync(
                uri, HttpCompletionOption.ResponseHeadersRead);
            response.EnsureSuccessStatusCode();

            await using var source = await response.Content.ReadAsStreamAsync();
            await using (var destination = new FileStream(
                temporaryPath,
                FileMode.CreateNew,
                FileAccess.Write,
                FileShare.None,
                81920,
                FileOptions.Asynchronous | FileOptions.SequentialScan))
            {
                await source.CopyToAsync(destination, 81920);
                if (destination.Length == 0)
                    return null;
            }

            File.Move(temporaryPath, cachePath, overwrite: true);
            return cachePath;
        }
        finally
        {
            if (File.Exists(temporaryPath))
            {
                try
                {
                    File.Delete(temporaryPath);
                }
                catch (IOException ex)
                {
                    Debug.WriteLine($"[Thumbnail] Could not remove temporary file: {ex}");
                }
                catch (UnauthorizedAccessException ex)
                {
                    Debug.WriteLine($"[Thumbnail] Could not remove temporary file: {ex}");
                }
            }
        }
    }
}
