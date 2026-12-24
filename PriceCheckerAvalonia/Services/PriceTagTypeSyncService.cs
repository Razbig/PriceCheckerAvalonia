using PriceCheckerAvalonia.Core.Services;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace PriceCheckerAvalonia.Services;

// Товари з типом цінника "КБ" (національний кешбек)
public sealed class PriceTagTypeSyncService
{
    private const string Url = "https://pim.almi.odesa.ua/RetailHelper/hs/api/v1/price_tag_type";
    private const string CashbackType = "КБ";
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromMinutes(2) };

    private readonly PriceCheckerAvalonia.Core.Services.LocalDatabase _localDb;

    public PriceTagTypeSyncService(PriceCheckerAvalonia.Core.Services.LocalDatabase localDb)
    {
        _localDb = localDb;
    }

    public async Task<int> SyncAsync(CancellationToken cancellationToken = default)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, Url);
        request.Headers.Authorization = new AuthenticationHeaderValue(
            "Basic",
            Convert.ToBase64String(Encoding.UTF8.GetBytes(
                $"{MediaContentService.Login}:{MediaContentService.Password}")));

        using var response = await Http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        response.EnsureSuccessStatusCode();

        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
        var articles = await ReadCashbackArticlesAsync(stream, cancellationToken);
        _localDb.ReplaceNationalCashback(articles);
        return articles.Count;
    }

    public static async Task<List<int>> ReadCashbackArticlesAsync(
        Stream stream, CancellationToken cancellationToken = default)
    {
        var root = await GzipJsonReader.DeserializeAsync<PriceTagTypeRoot>(stream, cancellationToken);
        if (root?.Types is not { Count: > 0 } types)
            throw new InvalidDataException("The price tag type response contains no types.");

        return types
            .Where(item => item.Type?.StartsWith(CashbackType, StringComparison.OrdinalIgnoreCase) == true)
            .Select(item => new string(item.Article.ToString().Where(char.IsDigit).ToArray()))
            .Select(digits => int.TryParse(digits, out var article) ? article : 0)
            .Where(article => article > 0)
            .Distinct()
            .ToList();
    }

    private sealed class PriceTagTypeRoot
    {
        public List<PriceTagTypeItem>? Types { get; set; }
    }

    private sealed class PriceTagTypeItem
    {
        // Приходить числом або рядком
        public JsonElement Article { get; set; }
        public string? Type { get; set; }
    }
}
