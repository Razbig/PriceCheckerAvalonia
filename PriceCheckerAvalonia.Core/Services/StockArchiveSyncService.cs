using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;

namespace PriceCheckerAvalonia.Core.Services;

public sealed class StockArchiveSyncService
{
    private const string DefaultUpdatesUrl = "https://pim.almi.odesa.ua/RetailHelper/hs/api/v1/price_and_stock_updates";
    private const string CursorKey = "stock_updates_from";
    private const int PageSize = 10000;
    private const int MaxPages = 50;
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromMinutes(5) };
    private static readonly string[] LastModifiedFormats =
    [
        "dd.MM.yyyy H:mm:ss",
        "d.MM.yyyy H:mm:ss",
        "yyyy-MM-ddTHH:mm:ss"
    ];
    private static readonly CultureInfo LastModifiedCulture = CultureInfo.GetCultureInfo("ru-RU");

    private readonly LocalDatabase _localDb;
    private readonly string _updatesUrl;

    public StockArchiveSyncService(LocalDatabase localDb, string updatesUrl = DefaultUpdatesUrl)
    {
        _localDb = localDb;
        _updatesUrl = updatesUrl;
    }

    public async Task<(int ReceivedCount, int ChangedCount)> SyncAsync(int shopId, CancellationToken cancellationToken = default)
    {
        if (shopId <= 0)
            throw new InvalidOperationException("Shop ID must be a positive number.");

        var url = $"https://storge.almi.odesa.ua/pricechecker/menu/StockAndPrice_{shopId}.json.gz";
        using var response = await Http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        response.EnsureSuccessStatusCode();

        await using var responseStream = await response.Content.ReadAsStreamAsync(cancellationToken);
        var root = await GzipJsonReader.DeserializeAsync<StockArchiveRoot>(responseStream, cancellationToken);

        var sourceRecords = root?.Products ?? throw new InvalidDataException("The stock archive does not contain a products list.");
        var records = sourceRecords
            .Where(item => item.Article > 0)
            .Select(ParseRecord)
            .ToList();

        if (records.Count == 0 && sourceRecords.Count > 0)
            throw new InvalidDataException("The stock archive contains no records with valid stock data.");

        // Магазин змінили під час завантаження
        if (_localDb.GetShopId() != shopId)
            return (0, 0);

        var changedCount = _localDb.UpsertStockRecords(records, isFullFile: records.Count > 0);
        if (records.Count > 0)
            SaveCursor(shopId, records.Max(record => record.LastModified));
        return (records.Count, changedCount);
    }

    // Лише зміни після останнього завантаження; для нового магазину — повний файл
    public async Task<(int ReceivedCount, int ChangedCount)> SyncUpdatesAsync(
        int shopId, AuthenticationHeaderValue authorization, CancellationToken cancellationToken = default)
    {
        if (ReadCursor(shopId) is not { } dateFrom)
            return await SyncAsync(shopId, cancellationToken);

        var records = new Dictionary<int, StockArchiveRecord>();
        for (var page = 1; page <= MaxPages; page++)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, _updatesUrl);
            request.Headers.Authorization = authorization;
            request.Content = new StringContent(
                JsonSerializer.Serialize(new
                {
                    page,
                    limit = PageSize,
                    store_code = shopId,
                    date_from = dateFrom.ToString("yyyy-MM-ddTHH:mm:ss", CultureInfo.InvariantCulture)
                }),
                Encoding.UTF8,
                "application/json");

            using var response = await Http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
            response.EnsureSuccessStatusCode();
            await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
            var root = await GzipJsonReader.DeserializeAsync<StockArchiveRoot>(stream, cancellationToken);
            var items = root?.Products ?? throw new InvalidDataException("The stock updates response does not contain a products list.");

            var knownCount = records.Count;
            foreach (var record in items.Where(item => item.Article > 0).Select(ParseRecord))
            {
                if (!records.TryGetValue(record.Article, out var known) || known.LastModified <= record.LastModified)
                    records[record.Article] = record;
            }

            if (items.Count < PageSize || records.Count == knownCount)
                break;
        }

        if (records.Count == 0 || _localDb.GetShopId() != shopId)
            return (0, 0);

        var changedCount = _localDb.UpsertStockRecords(records.Values);
        SaveCursor(shopId, records.Values.Max(record => record.LastModified));
        return (records.Count, changedCount);
    }

    private void SaveCursor(int shopId, DateTime lastModified)
        => _localDb.SetSetting(CursorKey, $"{shopId}|{lastModified.ToString("O", CultureInfo.InvariantCulture)}");

    private DateTime? ReadCursor(int shopId)
    {
        var parts = _localDb.GetSetting(CursorKey)?.Split('|');
        return parts is { Length: 2 } && parts[0] == shopId.ToString(CultureInfo.InvariantCulture) &&
               DateTime.TryParse(parts[1], CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var value)
            ? value
            : null;
    }

    private static StockArchiveRecord ParseRecord(StockArchiveItem item)
    {
        if (!DateTime.TryParseExact(
                item.LastModified,
                LastModifiedFormats,
                LastModifiedCulture,
                DateTimeStyles.None,
                out var lastModified))
        {
            throw new InvalidDataException(
                $"Invalid LastModified value for article {item.Article}: '{item.LastModified}'.");
        }

        return new StockArchiveRecord
        {
            Article = item.Article,
            Quantity = item.Quantity,
            LastModified = lastModified
        };
    }

    private sealed class StockArchiveRoot
    {
        [JsonPropertyName("products")]
        public System.Collections.Generic.List<StockArchiveItem> Products { get; set; } = new();
    }

    private sealed class StockArchiveItem
    {
        [JsonPropertyName("article")]
        [JsonNumberHandling(JsonNumberHandling.AllowReadingFromString)]
        public int Article { get; set; }

        [JsonPropertyName("quantity")]
        [JsonNumberHandling(JsonNumberHandling.AllowReadingFromString)]
        public decimal Quantity { get; set; }

        [JsonPropertyName("LastModified")]
        public string LastModified { get; set; } = string.Empty;
    }
}
