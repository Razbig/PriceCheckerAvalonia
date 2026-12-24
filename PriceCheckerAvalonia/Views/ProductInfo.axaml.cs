using Avalonia;
using Avalonia.Controls;
using Avalonia.Markup.Xaml;
using Avalonia.Media.Imaging;
using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using PriceCheckerAvalonia.Core.Model;
using PriceCheckerAvalonia.Services;

namespace PriceCheckerAvalonia.Views;

public partial class ProductInfo : UserControl
{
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

        HeaderText.Text = product.NationalCashback ? "НАЦІОНАЛЬНИЙ КЕШБЕК" : "ПРО ТОВАР";
        ProductName.Text = product.Name ?? string.Empty;
        ProductArticle.Text = $"артикул: {product.Article} /";
        // "0" приходить замість одиниці в кількох товарів
        var unit = string.IsNullOrWhiteSpace(product.BaseUnit) || product.BaseUnit == "0" ? "шт." : product.BaseUnit;
        ProductAvailability.Text = product.StockQty <= 0
            ? "відсутній"
            : $"в наявності {product.StockQty} {unit}";
        ProductAvailability.Foreground = product.StockQty <= 0
            ? Avalonia.Media.Brushes.Red
            : Avalonia.Media.Brushes.Gray;
        if (product.Weight is decimal weight)
        {
            ProductAvailability.Text = $"вага {weight:0.000} кг";
            ProductAvailability.Foreground = Avalonia.Media.Brushes.Gray;
        }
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
        Category.Text = string.IsNullOrEmpty(product.Category) ? "Категорія: -" : $"Категорія: {product.Category}";
        Country.Text = string.IsNullOrEmpty(product.Country) ? "Країна: -" : $"Країна: {product.Country}";
        ProductType.Text = string.IsNullOrEmpty(product.ProductType) ? "Вид продукції: -" : $"Вид продукції: {product.ProductType}";
        Brand.Text = string.IsNullOrEmpty(product.Brand) ? "" : $"Торгова марка: {product.Brand}";

        if (!string.IsNullOrWhiteSpace(product.ImagePath))
            _ = LoadProductImageAsync(product.ImagePath, _imageLoadCancellation.Token);
    }

    private async Task LoadProductImageAsync(string path, CancellationToken cancellationToken)
    {
        try
        {
            var bitmap = await ThumbnailCacheService.LoadAsync(path, 600, cancellationToken);
            if (bitmap != null && !cancellationToken.IsCancellationRequested)
                ProductImage.Source = bitmap;
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[ProductImage] Failed to load image '{path}': {ex}");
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
