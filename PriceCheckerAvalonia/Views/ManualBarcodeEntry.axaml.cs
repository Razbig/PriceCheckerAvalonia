using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Markup.Xaml;
using Avalonia.Media.Imaging;
using PriceCheckerAvalonia.Core.Model;
using PriceCheckerAvalonia.Core.Services;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System;
using System.Threading;
using System.Threading.Tasks;

namespace PriceCheckerAvalonia.Views;

public partial class ManualBarcodeEntry : UserControl
{
    private static readonly HttpClient ThumbnailHttpClient = new() { Timeout = TimeSpan.FromSeconds(8) };
    private static readonly ConcurrentDictionary<string, Task<Bitmap?>> ThumbnailCache = new();
    private static readonly SemaphoreSlim ThumbnailLoadSemaphore = new(3, 3);
    private readonly LocalDatabase? _localDb;
    private readonly SemaphoreSlim _searchSemaphore = new(1, 1);
    private bool _isUkrainian = true;
    private CancellationTokenSource? _searchCancellation;
    private long _searchVersion;
    private List<Product> _results = new();

    public event Action<Product>? ProductSelected;
    public event Action<string>? CodeSubmitted;
    public event Action? Cancelled;

    public ManualBarcodeEntry(LocalDatabase? localDb)
    {
        _localDb = localDb;
        InitializeComponent();
        BuildKeyboard();
        if (ResultsScrollViewer is { } resultsViewer)
            resultsViewer.SizeChanged += (_, _) => LayoutResults();
    }

    public void FocusInput()
    {
        if (!IsLoaded)
        {
            Loaded -= FocusInputOnLoaded;
            Loaded += FocusInputOnLoaded;
            return;
        }

        SearchInput?.Focus();
    }

    private void FocusInputOnLoaded(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        Loaded -= FocusInputOnLoaded;
        FocusInput();
    }

    private void InitializeComponent() => AvaloniaXamlLoader.Load(this);

    private TextBox? SearchInput => this.FindControl<TextBox>("SearchTextBox");

    private Grid? ResultsGrid => this.FindControl<Grid>("ResultsPanel");

    private ScrollViewer? ResultsScrollViewer => this.FindControl<ScrollViewer>("ResultsViewer");

    private void BuildKeyboard()
    {
        var panel = this.FindControl<StackPanel>("KeyboardPanel");
        if (panel == null)
            return;

        panel.Children.Clear();
        AddKeyboardRow(panel, "1234567890");
        AddKeyboardRow(panel, _isUkrainian ? "йцукенгшщзхї" : "qwertyuiop");
        AddKeyboardRow(panel, _isUkrainian ? "фівапролджє" : "asdfghjkl");
        AddKeyboardRow(panel, _isUkrainian ? "ячсмитьбю" : "zxcvbnm");

        var actions = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Center,
            Spacing = 8
        };
        actions.Children.Add(CreateActionKey(_isUkrainian ? "UA" : "EN", ToggleLanguage, 90));
        actions.Children.Add(CreateActionKey("Пробіл", () => InsertText(" "), 170));
        actions.Children.Add(CreateActionKey("-", () => InsertText("-"), 70));
        actions.Children.Add(CreateActionKey("⌫", Backspace, 100));
        actions.Children.Add(CreateActionKey("Очистити", Clear, 140));
        panel.Children.Add(actions);
    }

    private void AddKeyboardRow(Panel panel, string keys)
    {
        var row = new Grid
        {
            ColumnSpacing = 6,
            HorizontalAlignment = HorizontalAlignment.Stretch
        };
        foreach (var _ in keys)
            row.ColumnDefinitions.Add(new ColumnDefinition(new GridLength(1, GridUnitType.Star)));

        for (var index = 0; index < keys.Length; index++)
        {
            var value = keys[index].ToString();
            var button = new Button
            {
                Content = value,
                Tag = value,
                Classes = { "KeyboardKey" },
                Height = 48,
                Margin = new Thickness(0, 0, 0, 0)
            };
            button.Click += KeyboardKey_Click;
            row.Children.Add(button);
            Grid.SetColumn(button, index);
        }

        panel.Children.Add(row);
    }

    private static Button CreateActionKey(string text, Action action, double width)
    {
        var button = new Button
        {
            Content = text,
            Width = width,
            Height = 48,
            Classes = { "KeyboardKey" },
            FontSize = 17
        };
        button.Click += (_, _) => action();
        return button;
    }

    private void KeyboardKey_Click(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        if (sender is Button { Tag: string value })
            InsertText(value);
    }

    private void InsertText(string value)
    {
        var input = SearchInput;
        if (input == null)
            return;

        var caret = input.CaretIndex;
        var text = input.Text ?? string.Empty;
        input.Text = text.Insert(caret, value);
        input.CaretIndex = caret + value.Length;
        FocusInput();
    }

    private void Backspace()
    {
        var input = SearchInput;
        var text = input?.Text ?? string.Empty;
        if (input != null && text.Length > 0)
        {
            var caret = input.CaretIndex;
            if (caret > 0)
            {
                input.Text = text.Remove(caret - 1, 1);
                input.CaretIndex = caret - 1;
            }
        }
        FocusInput();
    }

    private void Clear()
    {
        if (SearchInput != null)
            SearchInput.Text = string.Empty;
        FocusInput();
    }

    private void ToggleLanguage()
    {
        _isUkrainian = !_isUkrainian;
        BuildKeyboard();
        FocusInput();
    }

    private async void SearchTextBox_TextChanged(object? sender, TextChangedEventArgs e)
    {
        var query = SearchInput?.Text?.Trim() ?? string.Empty;
        var status = this.FindControl<TextBlock>("SearchStatus");
        var resultsGrid = ResultsGrid;
        if (resultsGrid == null)
            return;

        var version = Interlocked.Increment(ref _searchVersion);
        var cancellation = new CancellationTokenSource();
        var previousCancellation = _searchCancellation;
        _searchCancellation = cancellation;
        previousCancellation?.Cancel();

        resultsGrid.Children.Clear();
        _results = new List<Product>();

        if (string.IsNullOrWhiteSpace(query))
        {
            if (status != null)
                status.Text = "Введіть назву або штрихкод";
            if (ReferenceEquals(_searchCancellation, cancellation))
                _searchCancellation = null;
            cancellation.Dispose();
            return;
        }

        if (_localDb == null)
        {
            if (status != null)
                status.Text = "Локальна база товарів недоступна";
            if (ReferenceEquals(_searchCancellation, cancellation))
                _searchCancellation = null;
            cancellation.Dispose();
            return;
        }

        if (query.Length < 2)
        {
            if (status != null)
                status.Text = "Введіть щонайменше 2 символи";
            if (ReferenceEquals(_searchCancellation, cancellation))
                _searchCancellation = null;
            cancellation.Dispose();
            return;
        }

        if (status != null)
            status.Text = "Шукаю…";

        var acquired = false;
        try
        {
            await Task.Delay(180, cancellation.Token);
            await _searchSemaphore.WaitAsync(cancellation.Token);
            acquired = true;

            var matches = await Task.Run(() => _localDb.SearchProducts(query));
            if (cancellation.IsCancellationRequested || version != Volatile.Read(ref _searchVersion))
                return;

            _results = matches;
            LayoutResults();

            if (status != null)
                status.Text = matches.Count == 0
                    ? "Підходящих товарів не знайдено"
                    : $"Знайдено товарів: {matches.Count}";
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            if (!cancellation.IsCancellationRequested && version == Volatile.Read(ref _searchVersion) && status != null)
                status.Text = $"Помилка пошуку: {ex.Message}";
        }
        finally
        {
            if (acquired)
                _searchSemaphore.Release();

            if (ReferenceEquals(_searchCancellation, cancellation))
                _searchCancellation = null;

            cancellation.Dispose();
        }
    }

    private Button CreateProductTile(Product product)
    {
        var image = new Image
        {
            Width = 104,
            Height = 104,
            Stretch = Avalonia.Media.Stretch.UniformToFill,
            Tag = product.ImagePath
        };
        var placeholder = new TextBlock
        {
            Text = "Фото",
            Foreground = Avalonia.Media.Brushes.Gray,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        };
        var imageBox = new Grid { Width = 104, Height = 104 };
        imageBox.Children.Add(image);
        imageBox.Children.Add(placeholder);

        var details = new StackPanel { Spacing = 4, VerticalAlignment = VerticalAlignment.Center };
        details.Children.Add(new TextBlock
        {
            Text = product.Name,
            FontSize = 17,
            FontWeight = Avalonia.Media.FontWeight.SemiBold,
            Foreground = Avalonia.Media.Brushes.Black,
            TextWrapping = Avalonia.Media.TextWrapping.Wrap,
            MaxHeight = 50
        });
        details.Children.Add(new TextBlock
        {
            Text = $"Артикул: {product.Article}",
            FontSize = 14,
            Foreground = Avalonia.Media.Brushes.DimGray
        });
        var prices = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 10
        };
        if (product.PriceOld > product.Price)
        {
            prices.Children.Add(new TextBlock
            {
                Text = $"{product.PriceOld:0.00} грн",
                FontSize = 15,
                Foreground = Avalonia.Media.Brushes.DimGray,
                TextDecorations = Avalonia.Media.TextDecorations.Strikethrough,
                VerticalAlignment = VerticalAlignment.Center
            });
        }
        prices.Children.Add(new TextBlock
        {
            Text = $"{product.Price:0.00} грн",
            FontSize = 18,
            FontWeight = Avalonia.Media.FontWeight.Bold,
            Foreground = product.PriceOld > product.Price
                ? Avalonia.Media.Brushes.Red
                : Avalonia.Media.Brushes.Black
        });
        details.Children.Add(prices);

        var content = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions
            {
                new ColumnDefinition(new GridLength(104)),
                new ColumnDefinition(new GridLength(1, GridUnitType.Star))
            },
            ColumnSpacing = 12
        };
        content.Children.Add(imageBox);
        content.Children.Add(details);
        Grid.SetColumn(details, 1);

        var button = new Button
        {
            Content = content,
            Tag = product,
            MinHeight = 126,
            Margin = new Thickness(0, 0, 10, 10),
            Classes = { "ProductTile" },
            HorizontalContentAlignment = HorizontalAlignment.Left,
            HorizontalAlignment = HorizontalAlignment.Stretch
        };
        button.Click += (_, _) =>
        {
            if (button.Tag is Product selected)
                ProductSelected?.Invoke(selected);
        };

        if (!string.IsNullOrWhiteSpace(product.ImagePath))
            _ = LoadThumbnailAsync(image, placeholder, product.ImagePath);

        return button;
    }

    private void LayoutResults()
    {
        var panel = ResultsGrid;
        var availableWidth = ResultsScrollViewer?.Bounds.Width ?? 0;
        if (panel == null || availableWidth <= 0)
            return;

        const double gap = 12;
        const double minimumTileWidth = 400;
        var columns = Math.Max(1, (int)Math.Floor((availableWidth + gap) / (minimumTileWidth + gap)));
        var rows = (int)Math.Ceiling((double)_results.Count / columns);

        panel.Width = availableWidth;
        panel.ColumnDefinitions.Clear();
        panel.RowDefinitions.Clear();
        panel.Children.Clear();

        for (var column = 0; column < columns; column++)
            panel.ColumnDefinitions.Add(new ColumnDefinition(new GridLength(1, GridUnitType.Star)));
        for (var row = 0; row < rows; row++)
            panel.RowDefinitions.Add(new RowDefinition(GridLength.Auto));

        for (var index = 0; index < _results.Count; index++)
        {
            var tile = CreateProductTile(_results[index]);
            panel.Children.Add(tile);
            Grid.SetRow(tile, index / columns);
            Grid.SetColumn(tile, index % columns);
        }
    }

    private static async Task LoadThumbnailAsync(Image image, TextBlock placeholder, string path)
    {
        try
        {
            var bitmapTask = ThumbnailCache.GetOrAdd(path, LoadThumbnailAsync);
            var bitmap = await bitmapTask;
            if (bitmap == null)
                ((ICollection<KeyValuePair<string, Task<Bitmap?>>>)ThumbnailCache)
                    .Remove(new KeyValuePair<string, Task<Bitmap?>>(path, bitmapTask));

            if (bitmap != null && Equals(image.Tag, path))
            {
                image.Source = bitmap;
                placeholder.IsVisible = false;
            }
        }
        catch
        {
        }
    }

    private static async Task<Bitmap?> LoadThumbnailAsync(string path)
    {
        await ThumbnailLoadSemaphore.WaitAsync();
        try
        {
            if (Uri.TryCreate(path, UriKind.Absolute, out var uri) &&
                (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps))
            {
                await using var response = await ThumbnailHttpClient.GetStreamAsync(uri);
                using var buffer = new MemoryStream();
                await response.CopyToAsync(buffer);
                if (buffer.Length == 0)
                    return null;

                var imageData = buffer.ToArray();
                return await Task.Run(() =>
                {
                    using var imageStream = new MemoryStream(imageData);
                    return Bitmap.DecodeToWidth(imageStream, 128);
                });
            }

            var localPath = Uri.TryCreate(path, UriKind.Absolute, out uri) && uri.IsFile
                ? uri.LocalPath
                : path;
            if (!File.Exists(localPath))
                return null;

            return await Task.Run(() =>
            {
                using var stream = File.OpenRead(localPath);
                return Bitmap.DecodeToWidth(stream, 128);
            });
        }
        catch
        {
            return null;
        }
        finally
        {
            ThumbnailLoadSemaphore.Release();
        }
    }

    private void SearchTextBox_KeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            SubmitCode();
            e.Handled = true;
        }
    }

    private void SubmitCode_Click(object? sender, Avalonia.Interactivity.RoutedEventArgs e) => SubmitCode();

    private void SubmitCode()
    {
        var value = SearchInput?.Text?.Trim();
        if (!string.IsNullOrWhiteSpace(value))
            CodeSubmitted?.Invoke(value);
    }

    private void Cancel_Click(object? sender, Avalonia.Interactivity.RoutedEventArgs e) => Cancelled?.Invoke();
}
