using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Layout;
using PriceCheckerAvalonia.Core.Model;
using PriceCheckerAvalonia.ViewModels;

namespace PriceCheckerAvalonia.Views;

public partial class StoreSelectorView : UserControl
{
    private readonly SettingsViewModel _viewModel;
    private bool _loadFailed;
    private ListBox StoreListControl => this.FindControl<ListBox>("StoreList")!;
    private TextBlock StatusTextControl => this.FindControl<TextBlock>("StatusText")!;

    public event Action? StoreChosen;
    public event Action? Cancelled;

    public StoreSelectorView() : this(new SettingsViewModel(null))
    {
    }

    public StoreSelectorView(SettingsViewModel viewModel)
    {
        InitializeComponent();
        _viewModel = viewModel ?? throw new ArgumentNullException(nameof(viewModel));
        DataContext = viewModel;
        BuildKeyboard();
        StoreListControl.SelectedItem = viewModel.SelectedStore;
    }

    private void InitializeComponent()
    {
        Avalonia.Markup.Xaml.AvaloniaXamlLoader.Load(this);
    }

    private async void StoreSelectorView_Loaded(object? sender, RoutedEventArgs e)
    {
        if (Design.IsDesignMode)
            return;

        StatusTextControl.Text = "Завантаження магазинів…";
        SearchInput.Focus();
        var loaded = await _viewModel.LoadStoresFromRemoteAsync();
        StoreListControl.SelectedItem = _viewModel.SelectedStore;
        _loadFailed = !loaded;
        UpdateStatus();
    }

    private void SearchTextBox_TextChanged(object? sender, TextChangedEventArgs e)
    {
        UpdateStatus();
    }

    private TextBox SearchInput => this.FindControl<TextBox>("SearchTextBox")!;
    private StackPanel KeyboardPanelControl => this.FindControl<StackPanel>("KeyboardPanel")!;

    private bool _isUkrainian = true;

    private void BuildKeyboard()
    {
        var panel = KeyboardPanelControl;
        panel.Children.Clear();
        AddKeyboardRow(panel, "1234567890");
        AddKeyboardRow(panel, _isUkrainian ? "йцукенгшщзхї" : "qwertyuiop");
        AddKeyboardRow(panel, _isUkrainian ? "фівапролджє" : "asdfghjkl");
        AddKeyboardRow(panel, _isUkrainian ? "ячсмитьбю" : "zxcvbnm");

        var actions = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Center,
            Spacing = 6
        };
        actions.Children.Add(CreateActionKey(_isUkrainian ? "UA" : "EN", ToggleLanguage, 64));
        actions.Children.Add(CreateActionKey("Пробіл", () => InsertText(" "), 110));
        actions.Children.Add(CreateActionKey("-", () => InsertText("-"), 50));
        actions.Children.Add(CreateActionKey("⌫", Backspace, 64));
        actions.Children.Add(CreateActionKey("Очистити", Clear, 110));
        panel.Children.Add(actions);
    }

    private void AddKeyboardRow(Panel panel, string keys)
    {
        var row = new Grid
        {
            ColumnSpacing = 5,
            HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Stretch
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
                Height = 42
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
            Height = 42,
            Classes = { "KeyboardKey" },
            FontSize = 15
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
        var caret = input.CaretIndex;
        var text = input.Text ?? string.Empty;
        input.Text = text.Insert(caret, value);
        input.CaretIndex = caret + value.Length;
        input.Focus();
    }

    private void Backspace()
    {
        var input = SearchInput;
        var text = input.Text ?? string.Empty;
        var caret = input.CaretIndex;
        if (text.Length > 0 && caret > 0)
        {
            input.Text = text.Remove(caret - 1, 1);
            input.CaretIndex = caret - 1;
        }
        input.Focus();
    }

    private void Clear()
    {
        SearchInput.Text = string.Empty;
        SearchInput.Focus();
    }

    private void ToggleLanguage()
    {
        _isUkrainian = !_isUkrainian;
        BuildKeyboard();
        SearchInput.Focus();
    }

    private void UpdateStatus()
    {
        if (_loadFailed)
        {
            StatusTextControl.Text = "Не вдалося завантажити магазини. Перевірте з’єднання.";
        }
        else if (_viewModel.FilteredStores.Count == 0 && !string.IsNullOrWhiteSpace(_viewModel.StoreSearchText))
        {
            StatusTextControl.Text = "За цим запитом магазинів не знайдено.";
        }
        else if (_viewModel.FilteredStores.Count == 0)
        {
            StatusTextControl.Text = "Список магазинів порожній.";
        }
        else
        {
            StatusTextControl.Text = $"Знайдено магазинів: {_viewModel.FilteredStores.Count}";
        }
    }

    private void Choose_Click(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        if (StoreListControl.SelectedItem is not Store selectedStore)
        {
            StatusTextControl.Text = "Спочатку оберіть магазин зі списку.";
            return;
        }

        _viewModel.SelectedStore = selectedStore;
        StoreChosen?.Invoke();
    }

    private void Cancel_Click(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        Cancelled?.Invoke();
    }
}
