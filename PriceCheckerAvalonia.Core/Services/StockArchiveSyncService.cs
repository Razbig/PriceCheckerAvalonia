using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;

namespace PriceCheckerAvalonia.Core.Services;

public sealed class StockArchiveSyncService
{
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromMinutes(5) };
    private static readonly string[] LastModifiedFormats =
    [
        "dd.MM.yyyy H:mm:ss",
        "d.MM.yyyy H:mm:ss"
    ];
    private static readonly CultureInfo LastModifiedCulture = CultureInfo.GetCultureInfo("ru-RU");

    private readonly LocalDatabase _localDb;

    public StockArchiveSyncService(LocalDatabase localDb)
    {
        _localDb = localDb;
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

        var changedCount = _localDb.UpsertStockRecords(records);
        return (records.Count, changedCount);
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
        public int Article { get; set; }

        [JsonPropertyName("quantity")]
        public decimal Quantity { get; set; }

        [JsonPropertyName("LastModified")]
        public string LastModified { get; set; } = string.Empty;
    }
}
