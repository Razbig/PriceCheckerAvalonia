using System;
using System.Globalization;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Layout;
using Avalonia.Media;
using PriceCheckerAvalonia.Core.Model;
using PriceCheckerAvalonia.Core.Services;

namespace PriceCheckerAvalonia.Views;

public sealed class EventLogWindow : Window
{
    private const string Columns = "190,180,120,330,140,*";
    private readonly LocalDatabase _localDb;
    private readonly ListBox _list = new();
    private readonly TextBlock _status = new() { VerticalAlignment = VerticalAlignment.Center };

    public EventLogWindow(LocalDatabase localDb)
    {
        _localDb = localDb;

        Title = "Журнал подій";
        Width = 1250;
        Height = 760;
        MinWidth = 900;
        MinHeight = 500;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;

        var refresh = new Button { Content = "Оновити", Height = 44, VerticalContentAlignment = VerticalAlignment.Center };
        refresh.Click += async (_, _) => await RefreshAsync();

        var commands = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 16,
            Margin = new Thickness(0, 0, 0, 12),
            Children = { refresh, _status }
        };

        var header = CreateRow(FontWeight.Bold,
            "Період", "Пристрій", "Джерело", "Подія", "Числове значення", "Значення");
        header.Margin = new Thickness(12, 0, 12, 6);

        _list.ItemTemplate = new FuncDataTemplate<EventLogEntry>((entry, _) => entry == null
            ? null
            : CreateRow(FontWeight.Normal,
                FormatTime(entry.CreatedAt),
                entry.Device,
                entry.Source,
                entry.Event,
                entry.NumericValue?.ToString("0.00", CultureInfo.CurrentCulture),
                entry.Value));

        var root = new Grid { Margin = new Thickness(18), RowDefinitions = new RowDefinitions("Auto,Auto,*") };
        Grid.SetRow(header, 1);
        Grid.SetRow(_list, 2);
        root.Children.Add(commands);
        root.Children.Add(header);
        root.Children.Add(_list);
        Content = root;

        Opened += async (_, _) => await RefreshAsync();
    }

    private async Task RefreshAsync()
    {
        try
        {
            var events = await Task.Run(() => _localDb.GetRecentEvents());
            _list.ItemsSource = events;
            _status.Text = $"Показано останніх подій: {events.Count}";
        }
        catch (Exception ex)
        {
            _status.Text = $"Не вдалося прочитати журнал: {ex.Message}";
        }
    }

    private static Grid CreateRow(FontWeight weight, params string?[] values)
    {
        var row = new Grid { ColumnDefinitions = new ColumnDefinitions(Columns), ColumnSpacing = 12 };
        for (var i = 0; i < values.Length; i++)
        {
            var cell = new TextBlock
            {
                Text = values[i],
                FontWeight = weight,
                TextTrimming = TextTrimming.CharacterEllipsis,
                TextAlignment = i == 4 ? TextAlignment.Right : TextAlignment.Left
            };
            Grid.SetColumn(cell, i);
            row.Children.Add(cell);
        }

        return row;
    }

    private static string FormatTime(string createdAt)
        => DateTime.TryParse(createdAt, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var time)
            ? time.ToLocalTime().ToString("dd.MM.yyyy HH:mm:ss", CultureInfo.InvariantCulture)
            : createdAt;
}
