using Avalonia;
using Avalonia.Controls;
using Avalonia.Markup.Xaml;
using Avalonia.Media.Imaging;
using System;
using System.IO;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using PriceCheckerAvalonia.Core.Model;

namespace PriceCheckerAvalonia.Views;

public partial class ProductInfo : UserControl
{
    private static readonly Lazy<HttpClient> ImageHttpClient =
        new(() => new HttpClient { Timeout = TimeSpan.FromSeconds(10) });
    private CancellationTokenSource? _imageLoadCancellation;

    public ProductInfo()
    {
        InitializeComponent();
    }

    public void SetProduct(Product product)
    {
        if (product is null) return;

        _imageLoadCancellation?.Cancel();
        _imageLoadCancellation?.Dispose();
        _imageLoadCancellation = new CancellationTokenSource();

        ProductName.Text = product.Name ?? string.Empty;
        ProductArticle.Text = $"артикул: {product.Article} /";
        ProductAvailability.Text = product.StockQty <= 0
            ? "відсутній"
            : $"в наявності {product.StockQty} шт.";
        ProductAvailability.Foreground = product.StockQty <= 0
            ? Avalonia.Media.Brushes.Red
            : Avalonia.Media.Brushes.Gray;
        ProductPrice.Text = string.Format("{0:0.00} грн", product.Price);
        OldPrice.Text = string.Format("{0:0.00} грн", product.PriceOld);
        var hasDiscount = product.PriceOld > product.Price && product.PriceOld > 0;
        OldPrice.IsVisible = hasDiscount;
        DiscountBadge.IsVisible = hasDiscount;
        if (hasDiscount)
        {
            var discountPercent = Math.Round(
                (product.PriceOld - product.Price) / product.PriceOld * 100,
                MidpointRounding.AwayFromZero);
            DiscountText.Text = $"-{discountPercent:0}%";
        }
        ProductType.Text = string.IsNullOrEmpty(product.ProductType) ? "Вид продукції: -" : $"Вид продукції: {product.ProductType}";
        Brand.Text = string.IsNullOrEmpty(product.Brand) ? "" : $"Торгова марка: {product.Brand}";

        if (!string.IsNullOrEmpty(product.ImagePath))
        {
            try
            {
                var path = product.ImagePath;
                if (System.IO.File.Exists(path))
                {
                    ProductImage.Source = new Bitmap(path);
                }
                else if (Uri.TryCreate(path, UriKind.Absolute, out var uri) &&
                         (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps))
                {
                    _ = LoadRemoteImageAsync(uri, _imageLoadCancellation.Token);
                }
            }
            catch
            {
                // ignore image loading errors
            }
        }
    }

    private async Task LoadRemoteImageAsync(Uri uri, CancellationToken cancellationToken)
    {
        try
        {
            var bytes = await ImageHttpClient.Value.GetByteArrayAsync(uri, cancellationToken);
            var bitmap = await Task.Run(() =>
            {
                using var stream = new MemoryStream(bytes);
                return Bitmap.DecodeToWidth(stream, 600);
            }, cancellationToken);

            if (!cancellationToken.IsCancellationRequested)
                ProductImage.Source = bitmap;
        }
        catch (OperationCanceledException)
        {
        }
        catch
        {
        }
    }

    public void SetImageFromFile(string path)
    {
        if (string.IsNullOrEmpty(path)) return;

        ProductImage.Source = null;
        try
        {
            if (System.IO.File.Exists(path))
            {
                var bytes = System.IO.File.ReadAllBytes(path);
                var ms2 = new System.IO.MemoryStream(bytes);
                ProductImage.Source = new Bitmap(ms2);
            }
        }
        catch
        {
            // ignore
        }
    }
}
