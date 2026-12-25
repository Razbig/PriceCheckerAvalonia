using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;

namespace PriceCheckerAvalonia.Services;

public sealed class MediaContentService
{
    private const string Server = "https://pim.almi.odesa.ua/RetailHelper/hs/selfcheckout/media/";
    internal const string Login = "PriceChecker";
    internal const string Password = "PassPriceChecker";
    private const string PosId = "1001";
    private const long MinimumFileSize = 100_000;
    private const string CodeField = "Код";
    private const string DeletedField = "ПометкаУдаления";
    private const string PlayForPriceCheckerField = "ВідтворюватиПрайсчекер";
    private const string ChangedField = "Змінено";
    private static readonly object LogLock = new();
    private static readonly SemaphoreSlim UpdateSemaphore = new(1, 1);

    private readonly HttpClient _httpClient;
    private readonly string _mediaDirectory;

    public MediaContentService(string mediaDirectory)
    {
        _mediaDirectory = mediaDirectory;

        _httpClient = new HttpClient
        {
            Timeout = TimeSpan.FromMinutes(10)
        };
        _httpClient.DefaultRequestHeaders.Authorization = CreateAuthorization();
        _httpClient.DefaultRequestHeaders.Add("POSID", PosId);
    }

    internal static AuthenticationHeaderValue CreateAuthorization()
        => new("Basic", Convert.ToBase64String(Encoding.UTF8.GetBytes($"{Login}:{Password}")));

    public async Task<IReadOnlyList<string>> UpdateAsync(CancellationToken cancellationToken = default)
    {
        await UpdateSemaphore.WaitAsync(cancellationToken);
        try
        {
            Directory.CreateDirectory(_mediaDirectory);
            Log("Media synchronization started.");

            try
            {
                var catalog = await DownloadCatalogAsync(cancellationToken);
                Log($"Catalog received: {catalog.Count} records.");
                if (catalog.Count == 0)
                {
                    var localFiles = GetLocalVideoFiles();
                    Log($"No catalog records were parsed; retaining {localFiles.Count} local video(s).");
                    return localFiles;
                }

                var activeCodes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

                foreach (var item in catalog)
                {
                    cancellationToken.ThrowIfCancellationRequested();

                    if (string.IsNullOrWhiteSpace(item.Code))
                        continue;

                    var filePath = Path.Combine(_mediaDirectory, item.Code + ".mp4");
                    var metadataPath = filePath + ".meta";
                    var isActive = !item.Deleted && item.PlayForPriceChecker;
                    if (isActive)
                        Log($"Active media: {item.Code}, changed: {item.LastChanged}.");

                    if (isActive)
                        activeCodes.Add(item.Code);

                    try
                    {
                        if (!isActive)
                        {
                            DeleteIfExists(filePath);
                            DeleteIfExists(metadataPath);
                        }
                        else if (!File.Exists(filePath) || !string.Equals(ReadMetadata(metadataPath), item.LastChanged, StringComparison.Ordinal))
                        {
                            await DownloadFileAsync(item.Code, filePath, metadataPath, item.LastChanged, cancellationToken);
                        }
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                    {
                        // Файл зараз відтворюється; повторимо під час наступного оновлення
                        Log($"Media {item.Code} skipped: {ex.Message}");
                    }
                }

                foreach (var file in Directory.EnumerateFiles(_mediaDirectory, "*.mp4"))
                {
                    var code = Path.GetFileNameWithoutExtension(file);
                    if (activeCodes.Contains(code))
                        continue;

                    try
                    {
                        DeleteIfExists(file);
                        DeleteIfExists(file + ".meta");
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                    {
                        Log($"Media {code} not deleted: {ex.Message}");
                    }
                }

                var files = GetLocalVideoFiles();
                Log($"Media synchronization completed. Local videos: {files.Count}.");
                return files;
            }
            catch (Exception ex)
            {
                Log($"Media synchronization failed: {ex}");
                throw;
            }
        }
        finally
        {
            UpdateSemaphore.Release();
        }
    }

    public void WriteDiagnostic(string message) => Log(message);

    public static string ReadDiagnosticLog()
    {
        try
        {
            var logFile = GetDiagnosticLogPath();
            return File.Exists(logFile) ? File.ReadAllText(logFile) : "Лог медіа порожній.";
        }
        catch (Exception ex)
        {
            return $"Не вдалося прочитати лог медіа: {ex.Message}";
        }
    }

    public static string GetDiagnosticLogPath() => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "PriceCheckerAvalonia",
        "media-sync.log");

    private async Task<IReadOnlyList<MediaCatalogItem>> DownloadCatalogAsync(CancellationToken cancellationToken)
    {
        using var response = await _httpClient.GetAsync(Server, cancellationToken);
        Log($"Media catalog response: HTTP {(int)response.StatusCode}; " +
            $"content type: {response.Content.Headers.ContentType?.MediaType ?? "unknown"}; " +
            $"content length: {response.Content.Headers.ContentLength?.ToString() ?? "unknown"}.");
        response.EnsureSuccessStatusCode();

        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
        using var document = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken);
        if (document.RootElement.ValueKind != JsonValueKind.Array)
            throw new InvalidDataException("Media catalog response is not a JSON array.");

        var elements = document.RootElement.EnumerateArray().ToArray();
        var result = new List<MediaCatalogItem>();
        var objectCount = 0;
        var missingCodeCount = 0;
        var deletedCount = 0;
        var enabledCount = 0;
        var activeCount = 0;
        var nonObjectCount = 0;

        for (var index = 0; index < elements.Length; index++)
        {
            var element = elements[index];
            if (element.ValueKind != JsonValueKind.Object)
            {
                nonObjectCount++;
                continue;
            }

            objectCount++;
            if (objectCount <= 3)
            {
                var fields = element.EnumerateObject()
                    .Select(property => property.Name)
                    .Take(40);
                Log($"Media catalog record {index + 1} field names: {string.Join(", ", fields)}.");
                Log("Expected field types: " +
                    $"{CodeField}={GetValueKind(element, CodeField)}; " +
                    $"{DeletedField}={GetValueKind(element, DeletedField)}; " +
                    $"{PlayForPriceCheckerField}={GetValueKind(element, PlayForPriceCheckerField)}; " +
                    $"{ChangedField}={GetValueKind(element, ChangedField)}.");
            }

            var code = GetString(element, CodeField);
            var deleted = GetBoolean(element, DeletedField);
            var playForPriceChecker = GetBoolean(element, PlayForPriceCheckerField);
            if (deleted)
                deletedCount++;
            if (playForPriceChecker)
                enabledCount++;

            if (string.IsNullOrWhiteSpace(code))
            {
                missingCodeCount++;
                continue;
            }

            if (!deleted && playForPriceChecker)
                activeCount++;

            result.Add(new MediaCatalogItem(
                code,
                deleted,
                playForPriceChecker,
                GetString(element, ChangedField)));
        }

        Log($"Media catalog JSON summary: array entries={elements.Length}; object entries={objectCount}; " +
            $"non-object entries={nonObjectCount}; entries with code={result.Count}; " +
            $"missing code={missingCodeCount}; deleted={deletedCount}; " +
            $"play-enabled={enabledCount}; active with code={activeCount}.");
        return result;
    }

    private static string GetValueKind(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) ? value.ValueKind.ToString() : "missing";

    private async Task DownloadFileAsync(
        string code,
        string destinationPath,
        string metadataPath,
        string lastChanged,
        CancellationToken cancellationToken)
    {
        var temporaryPath = destinationPath + ".tmp";
        DeleteIfExists(temporaryPath);

        using var response = await _httpClient.GetAsync(Server + Uri.EscapeDataString(code),
            HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        response.EnsureSuccessStatusCode();
        Log($"Downloading media {code}. HTTP {(int)response.StatusCode}.");

        await using (var input = await response.Content.ReadAsStreamAsync(cancellationToken))
        await using (var output = new FileStream(temporaryPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
        {
            await input.CopyToAsync(output, cancellationToken);
        }

        if (new FileInfo(temporaryPath).Length < MinimumFileSize)
        {
            DeleteIfExists(temporaryPath);
            throw new InvalidDataException($"Downloaded media file is too small: {code}");
        }

        File.Move(temporaryPath, destinationPath, true);
        await File.WriteAllTextAsync(metadataPath, lastChanged ?? string.Empty, cancellationToken);
        Log($"Downloaded media {code}: {new FileInfo(destinationPath).Length} bytes.");
    }

    private void Log(string message)
    {
        try
        {
            var logFile = GetDiagnosticLogPath();
            var directory = Path.GetDirectoryName(logFile);
            if (!string.IsNullOrEmpty(directory))
                Directory.CreateDirectory(directory);

            lock (LogLock)
                File.AppendAllText(logFile, $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {message}{Environment.NewLine}");
        }
        catch
        {
        }
    }

    private static string GetString(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) ? value.ToString() : string.Empty;

    private static bool GetBoolean(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) &&
        (value.ValueKind == JsonValueKind.True ||
         (value.ValueKind == JsonValueKind.String && bool.TryParse(value.GetString(), out var result) && result));

    private static string? ReadMetadata(string path) =>
        File.Exists(path) ? File.ReadAllText(path) : null;

    private IReadOnlyList<string> GetLocalVideoFiles() =>
        Directory.EnumerateFiles(_mediaDirectory)
            .Where(IsVideoFile)
            .OrderBy(Path.GetFileName, StringComparer.OrdinalIgnoreCase)
            .ToArray();

    private static void DeleteIfExists(string path)
    {
        if (File.Exists(path))
            File.Delete(path);
    }

    private static bool IsVideoFile(string path)
    {
        var extension = Path.GetExtension(path);
        return extension.Equals(".mp4", StringComparison.OrdinalIgnoreCase) ||
               extension.Equals(".avi", StringComparison.OrdinalIgnoreCase) ||
               extension.Equals(".mkv", StringComparison.OrdinalIgnoreCase) ||
               extension.Equals(".mov", StringComparison.OrdinalIgnoreCase) ||
               extension.Equals(".wmv", StringComparison.OrdinalIgnoreCase);
    }

    private sealed record MediaCatalogItem(
        string Code,
        bool Deleted,
        bool PlayForPriceChecker,
        string LastChanged);
}
