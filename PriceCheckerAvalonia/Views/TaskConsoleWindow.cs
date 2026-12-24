using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using PriceCheckerAvalonia.Core.Services;
using Microsoft.Extensions.Logging.Abstractions;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Text.RegularExpressions;

namespace PriceCheckerAvalonia.Views;

public sealed class TaskConsoleWindow : Window
{
    private const string ProductsUrl = "https://storge.almi.odesa.ua/pricechecker/menu/Products.json.gz";
    private readonly LocalDatabase _localDb;
    private readonly List<TaskDefinition> _tasks;
    private readonly ListBox _taskList = new();
    private readonly ListBox _historyList = new();
    private readonly TextBox _details = new();
    private readonly Button _runButton = new() { Content = "Запустити задачу" };
    private readonly Button _runAllButton = new() { Content = "Запустити все" };
    private bool _isRunning;
    private List<TaskRunHistoryEntry> _history = new();

    public TaskConsoleWindow(LocalDatabase localDb)
    {
        _localDb = localDb;
        _tasks = CreateTasks(localDb);

        Title = "Консоль завдань";
        Width = 1050;
        Height = 720;
        MinWidth = 800;
        MinHeight = 560;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Content = CreateContent();

        _taskList.SelectionChanged += (_, _) => UpdateRunButton();
        _historyList.SelectionChanged += (_, _) => ShowSelectedHistoryDetails();
        _runButton.Click += async (_, _) => await RunSelectedAsync();
        _runAllButton.Click += async (_, _) => await RunAllAsync();
        RefreshHistory();
        RefreshTaskList();
    }

    public static async Task RunTaskInBackgroundAsync(LocalDatabase localDb, string taskName)
    {
        var task = CreateTasks(localDb).FirstOrDefault(candidate => candidate.Name == taskName)
            ?? throw new ArgumentException($"Unknown task: {taskName}", nameof(taskName));

        var runId = localDb.StartTaskRun(task.Name);
        try
        {
            var result = await task.Execute();
            localDb.CompleteTaskRun(runId, "Успіх", result);
        }
        catch (Exception ex)
        {
            localDb.CompleteTaskRun(runId, "Помилка", ex.ToString());
        }
    }

    private static List<TaskDefinition> CreateTasks(LocalDatabase localDb)
    {
        return
        [
            new TaskDefinition("Завдання товарів", async () =>
            {
                var importer = new ApiImporter(localDb, NullLogger.Instance);
                var count = await importer.ImportFromGzipJsonUrlAsync(ProductsUrl);
                return $"Товари завантажені. Імпортовано товарів: {count}.";
            }),
            new TaskDefinition("Типи цінників", async () =>
            {
                var service = new PriceCheckerAvalonia.Services.PriceTagTypeSyncService(localDb);
                var count = await service.SyncAsync();
                return $"Типи цінників оновлено. Товарів з національним кешбеком: {count}.";
            }),
            new TaskDefinition("Синхронізація штрихкодів (t_bar)", async () =>
            {
                if (localDb.GetShopId() > 0 && string.IsNullOrEmpty(localDb.GetSetting("master_ip")) &&
                    !await PriceCheckerAvalonia.Services.MasterIpService.UpdateAsync(localDb))
                    throw new InvalidOperationException("Не вдалося отримати IP майстра магазину.");

                var count = await BarSyncHelper.FetchAndUpsertBarsAsync(localDb);
                return $"Синхронізація завершена. Оновлено записів: {count}.";
            }),
            new TaskDefinition("Синхронізація залишків у склад", async () =>
            {
                var service = new StockArchiveSyncService(localDb);
                var result = await service.SyncAsync(localDb.GetShopId());
                var latest = localDb.GetLatestStockLastModified();
                var latestText = latest?.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture) ?? "Н/A";
                return $"Одержано записів: {result.ReceivedCount}. Змінено: {result.ChangedCount}. Останній LastModified: {latestText}.";
            }),
            new TaskDefinition("Зміни залишків", async () =>
            {
                localDb.TrimTaskRuns("Зміни залишків", 20);
                var service = new StockArchiveSyncService(localDb);
                var result = await service.SyncUpdatesAsync(
                    localDb.GetShopId(),
                    PriceCheckerAvalonia.Services.MediaContentService.CreateAuthorization());
                return $"Одержано записів: {result.ReceivedCount}. Змінено: {result.ChangedCount}.";
            }),
            new TaskDefinition("Оновити розповсюджувачі", async () =>
            {
                var service = new PriceCheckerAvalonia.Services.MediaContentService(PriceCheckerAvalonia.Services.MediaStoragePaths.GetVideoFolder());
                var files = await service.UpdateAsync();
                return $"Розповсюджувачі оновлені. Завантажено файлів: {files.Count}.";
            })
        ];
    }

    private Control CreateContent()
    {
        var root = new Grid
        {
            Margin = new Thickness(18),
            RowDefinitions = new RowDefinitions
            {
                new RowDefinition(GridLength.Auto),
                new RowDefinition(GridLength.Auto),
                new RowDefinition(new GridLength(1, GridUnitType.Star)),
                new RowDefinition(new GridLength(150))
            }
        };

        var title = new TextBlock
        {
            Text = "Консоль завдань",
            FontSize = 26,
            FontWeight = Avalonia.Media.FontWeight.Bold,
            Margin = new Thickness(0, 0, 0, 12)
        };
        root.Children.Add(title);
        Grid.SetRow(title, 0);

        var commands = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            Margin = new Thickness(0, 0, 0, 12)
        };
        commands.Children.Add(_runButton);
        commands.Children.Add(_runAllButton);

        var refreshButton = new Button { Content = "Оновити дані" };
        refreshButton.Click += (_, _) =>
        {
            RefreshHistory();
            RefreshTaskList();
        };
        commands.Children.Add(refreshButton);

        var mediaLogButton = new Button { Content = "Лог медіа" };
        mediaLogButton.Click += (_, _) => ShowMediaLog();
        commands.Children.Add(mediaLogButton);

        root.Children.Add(commands);
        Grid.SetRow(commands, 1);

        var lists = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions
            {
                new ColumnDefinition(new GridLength(0.9, GridUnitType.Star)),
                new ColumnDefinition(new GridLength(1.1, GridUnitType.Star))
            },
            ColumnSpacing = 12
        };

        var taskPanel = CreateListPanel("Список завдань", _taskList);
        lists.Children.Add(taskPanel);
        Grid.SetColumn(taskPanel, 0);

        var historyPanel = CreateListPanel("Історія виконання", _historyList);
        lists.Children.Add(historyPanel);
        Grid.SetColumn(historyPanel, 1);

        root.Children.Add(lists);
        Grid.SetRow(lists, 2);

        _details.IsReadOnly = true;
        _details.AcceptsReturn = true;
        _details.TextWrapping = Avalonia.Media.TextWrapping.Wrap;
        _details.FontFamily = "Consolas";
        _details.Margin = new Thickness(0, 12, 0, 0);
        root.Children.Add(_details);
        Grid.SetRow(_details, 3);

        return root;
    }

    private static Control CreateListPanel(string heading, ListBox list)
    {
        var panel = new Grid
        {
            RowDefinitions = new RowDefinitions
            {
                new RowDefinition(GridLength.Auto),
                new RowDefinition(new GridLength(1, GridUnitType.Star))
            }
        };
        var label = new TextBlock
        {
            Text = heading,
            FontSize = 17,
            FontWeight = Avalonia.Media.FontWeight.SemiBold,
            Margin = new Thickness(0, 0, 0, 6)
        };
        panel.Children.Add(label);
        Grid.SetRow(label, 0);
        panel.Children.Add(list);
        Grid.SetRow(list, 1);
        return panel;
    }

    private async Task RunSelectedAsync()
    {
        if (_taskList.SelectedIndex < 0 || _taskList.SelectedIndex >= _tasks.Count)
            return;

        await RunTaskAsync(_tasks[_taskList.SelectedIndex]);
    }

    private async Task RunAllAsync()
    {
        if (_isRunning)
            return;

        SetRunning(true);
        try
        {
            foreach (var task in _tasks)
                await ExecuteTaskAsync(task);
        }
        finally
        {
            SetRunning(false);
            RefreshTaskList();
        }
    }

    private async Task RunTaskAsync(TaskDefinition task)
    {
        if (_isRunning)
            return;

        SetRunning(true);
        try
        {
            await ExecuteTaskAsync(task);
        }
        finally
        {
            SetRunning(false);
            RefreshTaskList();
        }
    }

    private async Task ExecuteTaskAsync(TaskDefinition task)
    {
        var runId = _localDb.StartTaskRun(task.Name);
        _details.Text = $"{task.Name}{Environment.NewLine}Статус: виконується";
        RefreshTaskList();

        try
        {
            var result = await task.Execute();
            _localDb.CompleteTaskRun(runId, "Успіх", result);
        }
        catch (Exception ex)
        {
            _localDb.CompleteTaskRun(runId, "Помилка", ex.ToString());
        }

        RefreshHistory();
        RefreshTaskList();
        if (_historyList.ItemCount > 0)
            _historyList.SelectedIndex = 0;
    }

    private void SetRunning(bool running)
    {
        _isRunning = running;
        _runButton.IsEnabled = !running;
        _runAllButton.IsEnabled = !running;
        _taskList.IsEnabled = !running;
    }

    private void RefreshTaskList()
    {
        var latestByName = _history
            .GroupBy(entry => entry.TaskName)
            .ToDictionary(group => group.Key, group => group.First());

        _taskList.ItemsSource = _tasks.Select(task =>
        {
            if (!latestByName.TryGetValue(task.Name, out var latest))
                return $"{task.Name}  |  Ще не запускалось";

            return $"{task.Name}  |  {latest.Status}  |  {FormatDate(latest.StartedAt)}";
        }).ToArray();

        if (_taskList.SelectedIndex < 0 && _tasks.Count > 0)
            _taskList.SelectedIndex = 0;

        UpdateRunButton();
    }

    private void RefreshHistory()
    {
        _history = _localDb.GetRecentTaskRuns();
        _historyList.ItemsSource = _history
            .Select(entry => $"[{entry.Status}] {entry.TaskName}  |  {FormatDate(entry.StartedAt)}")
            .ToArray();

        if (_history.Count == 0)
            _details.Text = "Історія запусків пуста. Спочатку виберіть і запустіть завдання.";
        else if (_historyList.SelectedIndex < 0)
            _historyList.SelectedIndex = 0;
    }

    private void ShowSelectedHistoryDetails()
    {
        var index = _historyList.SelectedIndex;
        if (index < 0 || index >= _history.Count)
            return;

        var entry = _history[index];
        _details.Text = $"Завдання: {entry.TaskName}{Environment.NewLine}" +
                        $"Статус: {entry.Status}{Environment.NewLine}" +
                        $"Розпочато: {FormatDate(entry.StartedAt)}{Environment.NewLine}" +
                        $"Завершено: {(string.IsNullOrEmpty(entry.FinishedAt) ? "–" : FormatDate(entry.FinishedAt))}{Environment.NewLine}{Environment.NewLine}" +
                        SanitizeText(entry.Details);
    }

    private void ShowMediaLog()
    {
        try
        {
            var path = PriceCheckerAvalonia.Services.MediaContentService.GetDiagnosticLogPath();
            var contents = File.Exists(path) ? File.ReadAllText(path) : "Файл журналу не знайдено.";
            _details.Text = SanitizeText($"Путь: {path}{Environment.NewLine}{Environment.NewLine}{contents}");
        }
        catch (Exception ex)
        {
            _details.Text = SanitizeText($"Не вдалося прочитати журнал: {ex.Message}");
        }
    }

    private void UpdateRunButton()
    {
        _runButton.IsEnabled = !_isRunning && _taskList.SelectedIndex >= 0;
    }

    private static string SanitizeText(string text)
    {
        return Regex.Replace(text, "\uFFFD+", "[пошкоджений текст]");
    }

    private static string FormatDate(string value)
    {
        return DateTime.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var date)
            ? date.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss")
            : value;
    }

    private sealed record TaskDefinition(string Name, Func<Task<string>> Execute);
}
