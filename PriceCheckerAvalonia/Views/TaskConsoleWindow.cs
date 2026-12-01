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

namespace PriceCheckerAvalonia.Views;

public sealed class TaskConsoleWindow : Window
{
    private const string ProductsUrl = "https://storge.almi.odesa.ua/pricechecker/menu/Products.json.gz";
    private readonly LocalDatabase _localDb;
    private readonly List<TaskDefinition> _tasks;
    private readonly ListBox _taskList = new();
    private readonly ListBox _historyList = new();
    private readonly TextBox _details = new();
    private readonly Button _runButton = new() { Content = "��������� �������" };
    private readonly Button _runAllButton = new() { Content = "��������� ��" };
    private bool _isRunning;
    private List<TaskRunHistoryEntry> _history = new();

    public TaskConsoleWindow(LocalDatabase localDb)
    {
        _localDb = localDb;
        _tasks =
        [
            new TaskDefinition("������ ������", async () =>
            {
                var importer = new ApiImporter(_localDb, NullLogger.Instance);
                var count = await importer.ImportFromGzipJsonUrlAsync(ProductsUrl);
                return $"������ ���������. ��������� ������: {count}.";
            }),
            new TaskDefinition("������������ ��������� (t_bar)", async () =>
            {
                var count = await BarSyncHelper.FetchAndUpsertBarsAsync(_localDb);
                return $"������������ ���������. �������� ������: {count}.";
            }),
            new TaskDefinition("������������ ������� � ������", async () =>
            {
                var service = new StockArchiveSyncService(_localDb);
                var result = await service.SyncAsync(_localDb.GetShopId());
                var latest = _localDb.GetLatestStockLastModified();
                var latestText = latest?.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture) ?? "�";
                return $"�������� ������: {result.ReceivedCount}. ������: {result.ChangedCount}. ������� LastModified: {latestText}.";
            }),
            new TaskDefinition("��������� ���������", async () =>
            {
                var service = new PriceCheckerAvalonia.Services.MediaContentService(GetVideoFolder());
                var files = await service.UpdateAsync();
                return $"��������� ���������. ��������� ����: {files.Count}.";
            })
        ];

        Title = "������� �������";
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
            Text = "������� �������",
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

        var refreshButton = new Button { Content = "������� ������" };
        refreshButton.Click += (_, _) =>
        {
            RefreshHistory();
            RefreshTaskList();
        };
        commands.Children.Add(refreshButton);

        var mediaLogButton = new Button { Content = "������ ����" };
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

        var taskPanel = CreateListPanel("������� ��������", _taskList);
        lists.Children.Add(taskPanel);
        Grid.SetColumn(taskPanel, 0);

        var historyPanel = CreateListPanel("������ �������", _historyList);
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
        _details.Text = $"{task.Name}{Environment.NewLine}������: ����������";
        RefreshTaskList();

        try
        {
            var result = await task.Execute();
            _localDb.CompleteTaskRun(runId, "������", result);
        }
        catch (Exception ex)
        {
            _localDb.CompleteTaskRun(runId, "�������", ex.ToString());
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
                return $"{task.Name}  |  �� �� �����������";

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
            _details.Text = "������ ������� ���� �������. ������� �������� �� �������� ���������� �������.";
        else if (_historyList.SelectedIndex < 0)
            _historyList.SelectedIndex = 0;
    }

    private void ShowSelectedHistoryDetails()
    {
        var index = _historyList.SelectedIndex;
        if (index < 0 || index >= _history.Count)
            return;

        var entry = _history[index];
        _details.Text = $"��������: {entry.TaskName}{Environment.NewLine}" +
                        $"������: {entry.Status}{Environment.NewLine}" +
                        $"�������: {FormatDate(entry.StartedAt)}{Environment.NewLine}" +
                        $"����������: {(string.IsNullOrEmpty(entry.FinishedAt) ? "�" : FormatDate(entry.FinishedAt))}{Environment.NewLine}{Environment.NewLine}" +
                        entry.Details;
    }

    private void ShowMediaLog()
    {
        try
        {
            var path = PriceCheckerAvalonia.Services.MediaContentService.GetDiagnosticLogPath();
            var contents = File.Exists(path) ? File.ReadAllText(path) : "���� ������� �� �� ��������.";
            _details.Text = $"����: {path}{Environment.NewLine}{Environment.NewLine}{contents}";
        }
        catch (Exception ex)
        {
            _details.Text = $"�� ������� ��������� ������ ����: {ex.Message}";
        }
    }

    private void UpdateRunButton()
    {
        _runButton.IsEnabled = !_isRunning && _taskList.SelectedIndex >= 0;
    }

    private static string FormatDate(string value)
    {
        return DateTime.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var date)
            ? date.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss")
            : value;
    }

    private static string GetVideoFolder()
    {
        var configuredFolder = Environment.GetEnvironmentVariable("PRICECHECKER_VIDEO_DIRECTORY");
        if (!string.IsNullOrWhiteSpace(configuredFolder))
            return Path.GetFullPath(configuredFolder);

        var userVideosFolder = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.MyVideos),
            "videos");
        if (Directory.Exists(userVideosFolder))
            return userVideosFolder;

        var appVideosFolder = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "PriceCheckerAvalonia",
            "videos");
        Directory.CreateDirectory(appVideosFolder);
        return appVideosFolder;
    }

    private sealed record TaskDefinition(string Name, Func<Task<string>> Execute);
}
