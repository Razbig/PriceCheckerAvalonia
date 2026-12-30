using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Markup.Xaml;
using System;
using System.Linq;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Diagnostics;
using System.Text;
using System.Threading.Tasks;
using System.Collections.Generic;
using Microsoft.Data.Sqlite;
using Avalonia.Styling;
using Avalonia.Threading;
using PriceCheckerAvalonia.ViewModels;
using PriceCheckerAvalonia.Core.Services;
using System.Reflection;
using PriceCheckerAvalonia.Core.Model;

namespace PriceCheckerAvalonia.Views;

public partial class Settings : UserControl
{
    // Дані, що залежать від магазину
    private static readonly string[] ShopTasks =
    [
        "Синхронізація штрихкодів (t_bar)",
        "Синхронізація залишків у склад",
        "Зміни залишків"
    ];

    private readonly SettingsViewModel _vm;
    private static Task _saving = Task.CompletedTask;
    private const double SamplePrice = 24.90;

    // Чекає, поки повзунок зупиниться
    private readonly DispatcherTimer _volumeTimer = new() { Interval = TimeSpan.FromMilliseconds(400) };
    private PriceCheckerAvalonia.Core.Services.LocalDatabase? _coreDbInstance;

    public Settings()
    {
        InitializeComponent();
        if (Design.IsDesignMode)
        {
            _vm = new SettingsViewModel(null);
            DataContext = _vm;
            UpdateSnowfallToggleIcon();
            return;
        }

        // Resolve Core LocalDatabase from App if available.
        var app = Avalonia.Application.Current as App;
        var localDb = app?.LocalDb; // App.LocalDb may be PriceCheckerAvalonia.Core.Services.LocalDatabase

        PriceCheckerAvalonia.Core.Services.LocalDatabase? coreDb = null;
        if (localDb is PriceCheckerAvalonia.Core.Services.LocalDatabase cd)
        {
            coreDb = cd;
        }
        else if (localDb != null)
        {
            try
            {
                var conn = localDb.OpenConnection();
                var csb = new Microsoft.Data.Sqlite.SqliteConnectionStringBuilder(conn.ConnectionString);
                var dbPath = csb.DataSource;
                if (!string.IsNullOrEmpty(dbPath))
                {
                    coreDb = new PriceCheckerAvalonia.Core.Services.LocalDatabase(dbPath);
                }
            }
            catch
            {
                coreDb = null;
            }
        }
        else
        {
            // App.LocalDb is null — try to create core LocalDatabase from standard LocalApplicationData path
            try
            {
                var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
                var appDir = System.IO.Path.Combine(localAppData, "PriceCheckerAvalonia");
                System.IO.Directory.CreateDirectory(appDir);
                var dbPath = System.IO.Path.Combine(appDir, "pricechecker.db");
                coreDb = new PriceCheckerAvalonia.Core.Services.LocalDatabase(dbPath);
            }
            catch (Exception ex)
            {
                // leave coreDb null but log for diagnostics
                Debug.WriteLine($"Failed to init core LocalDatabase in Settings: {ex.Message}");
            }
        }

        _coreDbInstance = coreDb;
        _vm = new SettingsViewModel(coreDb);
        DataContext = _vm;
        _vm.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == nameof(SettingsViewModel.IsSnowfallEnabled))
                UpdateSnowfallToggleIcon();
            if (args.PropertyName == nameof(SettingsViewModel.HasChanges))
                SaveChanges();
        };
        _volumeTimer.Tick += (_, _) => ApplyVolume();
        _vm.DeviceVolumeChanged += () =>
        {
            _volumeTimer.Stop();
            _volumeTimer.Start();
        };
        UpdateSnowfallToggleIcon();
        ShowDeviceInfo(app);

        _ = _vm.LoadDeviceVolumeAsync();
        _ = LoadAsync();
    }

    // Під час завантаження даних запис чекає на базу: спершу дочекатися його, щоб не показати старі значення
    private async Task LoadAsync()
    {
        await _saving;
        await _vm.InitializeAsync();
    }

    private void ShowDeviceInfo(App? app)
    {
        var ip = "—";
        var mac = "—";
        try
        {
            // Адаптер зі шлюзом — той, через який планшет працює в мережі
            foreach (var adapter in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (adapter.OperationalStatus != OperationalStatus.Up ||
                    adapter.NetworkInterfaceType == NetworkInterfaceType.Loopback)
                    continue;

                var props = adapter.GetIPProperties();
                var address = props.UnicastAddresses
                    .FirstOrDefault(a => a.Address.AddressFamily == AddressFamily.InterNetwork);
                if (address == null ||
                    !props.GatewayAddresses.Any(g => g.Address.AddressFamily == AddressFamily.InterNetwork))
                    continue;

                ip = address.Address.ToString();
                mac = BitConverter.ToString(adapter.GetPhysicalAddress().GetAddressBytes()).Replace('-', ':');
                break;
            }
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[Settings] Network info error: {ex.Message}");
        }

        this.FindControl<TextBlock>("DeviceIpText")!.Text = $"IP: {ip}";
        this.FindControl<TextBlock>("DeviceMacText")!.Text = $"MAC: {mac}";
        this.FindControl<TextBlock>("AppVersionText")!.Text = $"ver.: {app?.UpdateService?.CurrentVersion ?? "unknown"}";
    }

    private void ToggleSnowfall_Click(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        _vm.IsSnowfallEnabled = !_vm.IsSnowfallEnabled;
    }

    private void ToggleMusic_Click(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        _vm.IsMusicEnabled = !_vm.IsMusicEnabled;
    }

    private void UpdateSnowfallToggleIcon()
    {
        var strike = this.FindControl<Path>("SnowflakeStrike");
        if (strike != null)
            strike.IsVisible = !_vm.IsSnowfallEnabled;
    }

    private void InitializeComponent()
    {
        AvaloniaXamlLoader.Load(this);
    }

    public event Action<StoreSelectorView>? StoreSelectionRequested;

    private void ChooseStore_Click(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        StoreSelectionRequested?.Invoke(new StoreSelectorView(_vm));
    }

    private static async Task ReloadShopDataAsync(PriceCheckerAvalonia.Core.Services.LocalDatabase localDb)
    {
        try
        {
            foreach (var taskName in ShopTasks)
                await TaskConsoleWindow.RunTaskInBackgroundAsync(localDb, taskName);
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[Settings] Shop data reload failed: {ex}");
        }
    }

    // Зміни зберігаються одразу; записи йдуть по черзі, щоб лишився останній вибір
    private void SaveChanges()
    {
        if (!_vm.HasChanges || _coreDbInstance is not { } localDb)
            return;

        var printType = _vm.IsPrint32 ? "32" : "39";
        var snowfallEnabled = _vm.IsSnowfallEnabled;
        var musicEnabled = _vm.IsMusicEnabled;
        var design = _vm.Design;
        var designChanged = _vm.IsDesignChanged;
        var store = _vm.SelectedStore;
        _vm.MarkChangesSaved();

        var mainWindow = (Avalonia.Application.Current?.ApplicationLifetime
            as Avalonia.Controls.ApplicationLifetimes.IClassicDesktopStyleApplicationLifetime)?.MainWindow as MainWindow;
        mainWindow?.SetSnowfallEnabled(snowfallEnabled);
        PriceCheckerAvalonia.Services.BackgroundMusic.SetEnabled(musicEnabled);
        if (designChanged)
            PriceCheckerAvalonia.Services.BrandTheme.Apply(design);

        _saving = SaveAsync(_saving, localDb, printType, snowfallEnabled, musicEnabled, design, store);
    }

    private async void ApplyVolume()
    {
        _volumeTimer.Stop();
        var volume = (int)_vm.DeviceVolume;
        if (await Task.Run(() => PriceCheckerAvalonia.Services.SystemVolume.Set(volume)))
            PriceCheckerAvalonia.Services.PriceSpeaker.Speak(SamplePrice);
        else
            await ShowSystemSettingsAsync("Не вдалося змінити гучність пристрою.");
    }

    private async Task SaveAsync(
        Task previous,
        PriceCheckerAvalonia.Core.Services.LocalDatabase localDb,
        string printType,
        bool snowfallEnabled,
        bool musicEnabled,
        string design,
        Store? store)
    {
        await previous;
        try
        {
            var shopChanged = await Task.Run(() =>
            {
                localDb.SetPrintTypeDefault(printType);
                localDb.SetSetting("snowfall_enabled", snowfallEnabled ? "true" : "false");
                localDb.SetSetting(PriceCheckerAvalonia.Services.BackgroundMusic.SettingKey, musicEnabled ? "true" : "false");
                localDb.SetSetting(PriceCheckerAvalonia.Services.BrandTheme.SettingKey, design);
                if (store == null)
                    return false;

                var changed = store.ShopId != localDb.GetShopId();
                localDb.SetShop(store.ShopId, store.ShopName);
                return changed;
            });

            if (shopChanged)
                _ = Task.Run(() => ReloadShopDataAsync(localDb));
            else if (store != null)
                _ = Task.Run(() => PriceCheckerAvalonia.Services.MasterIpService.UpdateAsync(localDb));
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[Settings] Save failed: {ex}");
            _ = ShowSystemSettingsAsync("Не вдалося зберегти налаштування.");
        }
    }

    private async void CheckUpdates_Click(object sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        try
        {
            var app = Avalonia.Application.Current as App;
            var updateService = app?.UpdateService;

            if (updateService == null)
            {
                await ShowSystemSettingsAsync("Update service not initialized.");
                return;
            }

            var info = await updateService.CheckForUpdatesAsync();

            if (info == null)
            {
                await ShowSystemSettingsAsync(
                    "Оновлень не знайдено. Ваша версія актуальна.");
                return;
            }

            var owner =
                Avalonia.Application.Current?.ApplicationLifetime
                    is Avalonia.Controls.ApplicationLifetimes.IClassicDesktopStyleApplicationLifetime d
                    ? d.MainWindow as Window
                    : null;

            var wnd = new UpdateWindow(info, updateService);

            await wnd.ShowDialog(owner!);
        }
        catch (Exception ex)
        {
            await ShowSystemSettingsAsync(
                $"Помилка при перевірці оновлень: {ex.Message}");
        }
    }

    private async void ShowTaskConsole_Click(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        if (_coreDbInstance == null)
        {
            await ShowSystemSettingsAsync("Локальна база недоступна — консоль завдань не може зберігати історію.");
            return;
        }

        var owner = Avalonia.Application.Current?.ApplicationLifetime is Avalonia.Controls.ApplicationLifetimes.IClassicDesktopStyleApplicationLifetime desktop
            ? desktop.MainWindow as Window
            : null;
        await new TaskConsoleWindow(_coreDbInstance).ShowDialog(owner!);
    }

    private async void ShowEventLog_Click(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        if (_coreDbInstance == null)
        {
            await ShowSystemSettingsAsync("Локальна база недоступна.");
            return;
        }

        var owner = Avalonia.Application.Current?.ApplicationLifetime is Avalonia.Controls.ApplicationLifetimes.IClassicDesktopStyleApplicationLifetime desktop
            ? desktop.MainWindow as Window
            : null;
        await new EventLogWindow(_coreDbInstance).ShowDialog(owner!);
    }

    private async void ShowSystemSettings_Click(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        try
        {
            var sb = new StringBuilder();
            if (_coreDbInstance != null)
            {
                sb.AppendLine($"GetShopId(): {_coreDbInstance.GetShopId()}");
                sb.AppendLine($"GetShopName(): {_coreDbInstance.GetShopName()}");
                sb.AppendLine($"GetPrintTypeDefault(): {_coreDbInstance.GetPrintTypeDefault()}");
                sb.AppendLine($"master_ip: {_coreDbInstance.GetSetting("master_ip")} ");
            }
            else
            {
                var app = Avalonia.Application.Current as App;
                var ad = app?.LocalDb;
                if (ad != null)
                {
                    sb.AppendLine($"GetShopId(): {ad.GetShopId()}");
                    sb.AppendLine($"GetShopName(): {ad.GetShopName()}");
                    sb.AppendLine($"GetPrintTypeDefault(): {ad.GetPrintTypeDefault()}");
                    sb.AppendLine($"master_ip: {ad.GetSetting("master_ip")} ");
                }
            }

            sb.AppendLine("--- sync_meta rows ---");
            if (_coreDbInstance != null)
            {
                using var conn = _coreDbInstance.OpenConnection();
                conn.Open();
                using var cmd = conn.CreateCommand();
                cmd.CommandText = "SELECT key, value FROM sync_meta";
                using var rdr = cmd.ExecuteReader();
                while (rdr.Read())
                {
                    var k = rdr.IsDBNull(0) ? string.Empty : rdr.GetString(0);
                    var v = rdr.IsDBNull(1) ? string.Empty : rdr.GetString(1);
                    sb.AppendLine($"{k} = {v}");
                }
            }

            await ShowSystemSettingsAsync(sb.ToString());
        }
        catch { }
    }

    private async Task ShowSystemSettingsAsync(string output)
    {
        var dlg = new Window
        {
            Title = "System settings",
            Width = 700,
            Height = 400,
            Content = new StackPanel
            {
                Margin = new Thickness(10),
                Children =
                {
                    new ScrollViewer
                    {
                        Content = new TextBlock { Text = output },
                        Height = 320
                    },
                    new Button
                    {
                        Content = "Close",
                        Width = 120,
                        HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Center,
                        Margin = new Thickness(0,8,0,0)
                    }
                }
            }
        };

        if (dlg.Content is StackPanel sp && sp.Children.Count >= 2 && sp.Children[1] is Button closeBtn)
            closeBtn.Click += (_, _) => dlg.Close();

        var owner = Avalonia.Application.Current?.ApplicationLifetime is Avalonia.Controls.ApplicationLifetimes.IClassicDesktopStyleApplicationLifetime d
            ? d.MainWindow as Window
            : null;
        await dlg.ShowDialog(owner!);
    }

    private async void ShowAdmin_Click(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        try
        {
            if (_coreDbInstance == null)
            {
                await ShowSystemSettingsAsync("No local database instance available.");
                return;
            }

            var tables = new List<(string Name, long Count)>();
            using (var conn = _coreDbInstance.OpenConnection())
            {
                conn.Open();
                using var cmd = conn.CreateCommand();
                cmd.CommandText = "SELECT name FROM sqlite_master WHERE type='table' AND name NOT LIKE 'sqlite_%' ORDER BY name;";
                using var rdr = cmd.ExecuteReader();
                while (rdr.Read())
                {
                    tables.Add((rdr.GetString(0), 0));
                }
            }

            // get counts
            for (int i = 0; i < tables.Count; i++)
            {
                var t = tables[i].Name;
                try
                {
                    using var c2 = _coreDbInstance.OpenConnection();
                    c2.Open();
                    using var cmd2 = c2.CreateCommand();
                    cmd2.CommandText = $"SELECT COUNT(1) FROM \"{t}\";";
                    var cntObj = cmd2.ExecuteScalar();
                    long cnt = 0;
                    if (cntObj is long l) cnt = l; else if (cntObj is int ii) cnt = ii; else if (cntObj != null && long.TryParse(cntObj.ToString(), out var p)) cnt = p;
                    tables[i] = (t, cnt);
                }
                catch { tables[i] = (t, -1); }
            }

            // build dialog with list of tables and buttons
            var listBox = new ListBox { Width = 560, Height = 300 };
            var listItems = new List<object>();
            foreach (var t in tables)
            {
                var txt = t.Count >= 0 ? $"{t.Name} ({t.Count})" : $"{t.Name} (count error)";
                var item = new ListBoxItem { Content = txt, Tag = t.Name };
                listItems.Add(item);
            }
            listBox.ItemsSource = listItems;

            var viewBtn = new Button { Content = "Просмотреть топ 1000", Width = 160, IsEnabled = false };
            var closeBtn = new Button { Content = "Закрыть", Width = 120 };

            listBox.SelectionChanged += (_, __) => { viewBtn.IsEnabled = listBox.SelectedItem != null; };
            viewBtn.Click += async (_, __) =>
            {
                if (listBox.SelectedItem is ListBoxItem lbi && lbi.Tag is string tbl)
                {
                    await ShowTableTopRowsAsync(tbl);
                }
            };

            var dialog = new Window
            {
                Title = "Database tables",
                Width = 600,
                Height = 420,
                Content = new StackPanel
                {
                    Margin = new Thickness(10),
                    Children =
                    {
                        new TextBlock { Text = "Выберите таблицу для просмотра (первые 1000 строк):", FontWeight = Avalonia.Media.FontWeight.Bold, Margin = new Thickness(0,0,0,8) },
                        listBox,
                        new StackPanel { Orientation = Avalonia.Layout.Orientation.Horizontal, HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Center, Margin = new Thickness(0,8,0,0), Children = { viewBtn, closeBtn } }
                    }
                }
            };
            // attach close handler after dialog is created
            closeBtn.Click += (_, __) => dialog.Close();
            var owner = Avalonia.Application.Current?.ApplicationLifetime is Avalonia.Controls.ApplicationLifetimes.IClassicDesktopStyleApplicationLifetime d
                ? d.MainWindow as Window
                : null;

            await dialog.ShowDialog(owner!);
        }
        catch { }
    }

    private async void ShowAdministration_Click(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        Window? dialog = null;

        var viewTablesButton = new Button { Content = "Перегляд таблиць", Height = 56, Margin = new Thickness(0, 0, 0, 12) };
        var eventLogButton = new Button { Content = "Журнал подій", Height = 56, Margin = new Thickness(0, 0, 0, 12) };
        var taskConsoleButton = new Button { Content = "Консоль завдань", Height = 56, Margin = new Thickness(0, 0, 0, 12) };
        var systemSettingsButton = new Button { Content = "Системні налаштування", Height = 56 };

        dialog = new Window
        {
            Title = "Адміністрування",
            Width = 420,
            SizeToContent = Avalonia.Controls.SizeToContent.Height,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Content = new StackPanel
            {
                Margin = new Thickness(24),
                Spacing = 12,
                Children = { eventLogButton, viewTablesButton, taskConsoleButton, systemSettingsButton }
            }
        };

        viewTablesButton.Click += (_, args) =>
        {
            dialog.Close();
            ShowAdmin_Click(sender, args);
        };
        eventLogButton.Click += (_, args) =>
        {
            dialog.Close();
            ShowEventLog_Click(sender, args);
        };
        taskConsoleButton.Click += (_, args) =>
        {
            dialog.Close();
            ShowTaskConsole_Click(sender, args);
        };
        systemSettingsButton.Click += (_, args) =>
        {
            dialog.Close();
            ShowSystemSettings_Click(sender, args);
        };

        var owner = Avalonia.Application.Current?.ApplicationLifetime is Avalonia.Controls.ApplicationLifetimes.IClassicDesktopStyleApplicationLifetime desktop
            ? desktop.MainWindow as Window
            : null;
        await dialog.ShowDialog(owner!);
    }

    private async Task ShowTableTopRowsAsync(string tableName)
    {
        if (_coreDbInstance == null) return;

        try
        {
            var sb = new StringBuilder();
            using var conn = _coreDbInstance.OpenConnection();
            conn.Open();
            using var cmd = conn.CreateCommand();
            // limit to 1000 rows
            cmd.CommandText = $"SELECT * FROM \"{tableName}\" LIMIT 1000;";
            using var rdr = cmd.ExecuteReader();
            var cols = new List<string>();
            for (int i = 0; i < rdr.FieldCount; i++) cols.Add(rdr.GetName(i));

            // header
            sb.AppendLine(string.Join(" | ", cols));

            int row = 0;
            while (rdr.Read())
            {
                var vals = new string[rdr.FieldCount];
                for (int i = 0; i < rdr.FieldCount; i++)
                {
                    try
                    {
                        if (rdr.IsDBNull(i)) vals[i] = "NULL";
                        else
                        {
                            var o = rdr.GetValue(i);
                            vals[i] = o?.ToString() ?? string.Empty;
                        }
                    }
                    catch { vals[i] = "(err)"; }
                }
                sb.AppendLine(string.Join(" | ", vals));
                row++;
            }

            if (row == 0) sb.AppendLine("(no rows)");

            await ShowSystemSettingsAsync($"Table: {tableName}\n---\n" + sb.ToString());
        }
        catch (Exception ex)
        {
            await ShowSystemSettingsAsync($"Error reading table {tableName}: {ex.Message}");
        }
    }
}
