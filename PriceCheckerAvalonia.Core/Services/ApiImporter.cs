using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using PriceCheckerAvalonia.Core.Model;

namespace PriceCheckerAvalonia.Core.Services
{
    public class ApiImporter
    {
        private static readonly HttpClient Http = new();
        private readonly LocalDatabase _localDb;
        private readonly ILogger _logger;

        public ApiImporter(LocalDatabase localDb, ILogger logger)
        {
            _localDb = localDb;
            _logger = logger;
        }

        public async Task<int> ImportFromGzipJsonUrlAsync(string url, CancellationToken ct = default)
        {
            _logger.LogInformation("Starting import from {Url}", url);

            using var resp = await Http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct);
            resp.EnsureSuccessStatusCode();

            await using var responseStream = await resp.Content.ReadAsStreamAsync(ct);
            RootDto? root;
            try
            {
                root = await GzipJsonReader.DeserializeAsync<RootDto>(responseStream, ct);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to deserialize JSON from {Url}", url);
                throw;
            }

            if (root?.Products == null || root.Products.Count == 0)
            {
                _logger.LogInformation("No products found in feed {Url}", url);
                return 0;
            }

            var imagesDir = Path.Combine(Environment.CurrentDirectory, "images");
            Directory.CreateDirectory(imagesDir);

            var importedCount = 0;
            _localDb.UpsertProducts(ConvertProducts(
                root.Products,
                count => importedCount = count));

            if (importedCount > 0)
                _logger.LogInformation("Imported {Count} products from {Url}", importedCount, url);
            else
                _logger.LogInformation("No valid products to import from {Url}", url);

            return importedCount;
        }

        private IEnumerable<Product> ConvertProducts(
            IEnumerable<ProductDto> products,
            Action<int> updateImportedCount)
        {
            var importedCount = 0;
            updateImportedCount(importedCount);

            foreach (var productDto in products)
            {
                var product = ConvertProduct(productDto);
                if (product == null)
                    continue;

                updateImportedCount(++importedCount);
                yield return product;
            }
        }

        private Product? ConvertProduct(ProductDto productDto)
        {
            try
            {
                var articleRaw = productDto.Article ?? string.Empty;
                var digits = new string(articleRaw.Where(char.IsDigit).ToArray());
                if (!int.TryParse(digits, out var articleInt))
                {
                    _logger.LogWarning("Skipping product with invalid article '{ArticleRaw}'", articleRaw);
                    return null;
                }

                var product = new Product
                {
                    Article = articleInt,
                    Barcode = digits,
                    Name = productDto.Name ?? string.Empty,
                    Category = productDto.Category ?? string.Empty,
                    Price = 0.0,
                    Country = productDto.GetCharacteristicValue("Країна") ?? string.Empty,
                    Brand = productDto.GetCharacteristicValue("Торговельна марка") ?? string.Empty,
                    ProductType = productDto.GetCharacteristicValue("Вид продукції") ?? string.Empty,
                    StockQty = 0,
                    UpdatedAt = DateTime.UtcNow
                };

                var imageUrl = productDto.Media?.Url;
                if (!string.IsNullOrWhiteSpace(imageUrl))
                {
                    product.ImagePath = imageUrl;
                }

                return product;
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Failed to process product entry");
                return null;
            }
        }

        public async Task<IEnumerable<Product>> LoadProductsFromJsonAsync(string path)
        {
            await using var stream = File.OpenRead(path);
            var items = await JsonSerializer.DeserializeAsync<IEnumerable<Product>>(stream);
            return items ?? Array.Empty<Product>();
        }

        private class RootDto
        {
            [JsonPropertyName("products")]
            public List<ProductDto> Products { get; set; } = new();
        }

        private class ProductDto
        {
            [JsonPropertyName("article")]
            public string? Article { get; set; }

            [JsonPropertyName("Наименование")]
            public string? Name { get; set; }

            [JsonPropertyName("Category")]
            public string? Category { get; set; }

            [JsonPropertyName("base_unit")]
            public string? BaseUnit { get; set; }

            [JsonPropertyName("characteristics")]
            public List<CharacteristicDto> Characteristics { get; set; } = new();

            [JsonPropertyName("media")]
            public MediaDto? Media { get; set; }

            public string? GetCharacteristicValue(string name)
                => Characteristics?.FirstOrDefault(c => string.Equals(c.Name, name, StringComparison.OrdinalIgnoreCase))?.Value;
        }

        private class CharacteristicDto
        {
            [JsonPropertyName("name")]
            public string? Name { get; set; }

            [JsonPropertyName("value")]
            public string? Value { get; set; }
        }

        private class MediaDto
        {
            [JsonPropertyName("url")]
            public string? Url { get; set; }

            [JsonPropertyName("LastModified")]
            public DateTime LastModified { get; set; }
        }
    }
}
