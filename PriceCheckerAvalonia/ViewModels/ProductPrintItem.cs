using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;
using System.Windows.Input;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using PriceCheckerAvalonia.Core.Model;
using PriceCheckerAvalonia.Helpers;
using PriceCheckerAvalonia.Services;

namespace PriceCheckerAvalonia.ViewModels
{
    /// <summary>
    /// Обгортка над Product для екрана друку цінників:
    /// додає кількість, команди +/−/видалити та готові тексти ціни/знижки.
    /// Сам Product (модель з БД) лишається "чистим" і без UI-логіки.
    /// </summary>
    public class ProductPrintItem : INotifyPropertyChanged
    {
        public Product Product { get; }

        public string Name => Product.Name;

        /// <summary>Показуємо артикул, а якщо його нема — штрихкод</summary>
        public string ArticleText => Product.Article?.ToString() ?? Product.Barcode;

        private Bitmap? _imageBitmap;
        public Bitmap? ImageBitmap => _imageBitmap;

        private int _quantity = 1;
        public int Quantity
        {
            get => _quantity;
            set
            {
                if (value < 1) value = 1;
                if (_quantity == value) return;
                _quantity = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(DiscountText));
                ((RelayCommand)DecreaseCommand).RaiseCanExecuteChanged();
            }
        }

        /// <summary>Розмір цінника цього рядка: "32" або "39"</summary>
        public string PrintType { get; private set; }

        public bool IsPrint32
        {
            get => PrintType != "39";
            set => SetPrintType(value ? "32" : "39");
        }

        public bool IsPrint39
        {
            get => PrintType == "39";
            set => SetPrintType(value ? "39" : "32");
        }

        private void SetPrintType(string printType)
        {
            if (PrintType == printType) return;
            PrintType = printType;
            OnPropertyChanged(nameof(IsPrint32));
            OnPropertyChanged(nameof(IsPrint39));
        }

        /// <summary>Ціна за одну одиницю товару</summary>
        public string PriceText => Product.Price.ToString("0.00").Replace('.', ',');

        /// <summary>Розмір знижки за одну одиницю товару, якщо є стара ціна</summary>
        public string DiscountText => Product.PriceOld > Product.Price
            ? $"–{(Product.PriceOld - Product.Price):0.00}".Replace('.', ',')
            : string.Empty;

        public event Action<ProductPrintItem>? RemoveRequested;

        public ICommand IncreaseCommand { get; }
        public ICommand DecreaseCommand { get; }
        public ICommand RemoveCommand { get; }

        public ProductPrintItem(Product product, int quantity = 1, string printType = "32")
        {
            Product = product ?? throw new ArgumentNullException(nameof(product));
            _quantity = quantity < 1 ? 1 : quantity;
            PrintType = printType == "39" ? "39" : "32";

            IncreaseCommand = new RelayCommand(() => Quantity++);
            DecreaseCommand = new RelayCommand(() => Quantity--, () => Quantity > 1);
            RemoveCommand = new RelayCommand(() => RemoveRequested?.Invoke(this));
            _ = LoadImageAsync(Product.ImagePath);
        }

        private async Task LoadImageAsync(string? imagePath)
        {
            if (string.IsNullOrWhiteSpace(imagePath))
                return;

            try
            {
                var bitmap = await ThumbnailCacheService.LoadAsync(imagePath, 128);
                if (bitmap == null)
                    return;

                await Dispatcher.UIThread.InvokeAsync(() =>
                {
                    _imageBitmap = bitmap;
                    OnPropertyChanged(nameof(ImageBitmap));
                });
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[PrintProductImage] Failed to load image '{imagePath}': {ex}");
            }
        }

        public event PropertyChangedEventHandler? PropertyChanged;
        protected void OnPropertyChanged([CallerMemberName] string? name = null)
            => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    }
}
