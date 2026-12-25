using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using System;
using System.IO;
using PriceCheckerAvalonia.Core.Services;

namespace PriceCheckerAvalonia
{
    public partial class App : Application
    {
        public LocalDatabase? LocalDb { get; private set; }
        public PriceCheckerAvalonia.Services.UpdateService? UpdateService { get; private set; }
        private PriceCheckerAvalonia.Services.BackgroundTaskScheduler? _backgroundTaskScheduler;

        public override void Initialize()
        {
            AvaloniaXamlLoader.Load(this);
        }

        public override void OnFrameworkInitializationCompleted()
        {
            // The XAML previewer must not touch the database or start background tasks
            if (Design.IsDesignMode)
            {
                base.OnFrameworkInitializationCompleted();
                return;
            }

            // Initialize local database in user local app data
            try
            {
                var localAppData = Environment.GetFolderPath(
                    Environment.SpecialFolder.LocalApplicationData);

                var appDir = Path.Combine(
                    localAppData,
                    "PriceCheckerAvalonia");

                Directory.CreateDirectory(appDir);

                var dbPath = Path.Combine(
                    appDir,
                    "pricechecker.db");

                LocalDb = new LocalDatabase(dbPath);
                LocalDb.MarkInterruptedTaskRuns();
                PriceCheckerAvalonia.Services.EventLog.Write(
                    PriceCheckerAvalonia.Services.EventLog.App,
                    "Програму запущено",
                    typeof(App).Assembly.GetName().Version?.ToString(3));
            }
            catch
            {
                // If DB init fails, continue without it.
                LocalDb = null;
            }

            // Initialize Velopack update service
            try
            {
                UpdateService = new PriceCheckerAvalonia.Services.UpdateService();
            }
            catch
            {
                UpdateService = null;
            }

            if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
            {
                desktop.MainWindow = new MainWindow();
            }

            base.OnFrameworkInitializationCompleted();

            // Check for updates in background without blocking UI
            _ = CheckForUpdatesAtStartupAsync();

            if (LocalDb != null)
            {
                _backgroundTaskScheduler = new PriceCheckerAvalonia.Services.BackgroundTaskScheduler(LocalDb);
                _backgroundTaskScheduler.Start();

                if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktopLifetime)
                    desktopLifetime.Exit += (_, _) => _backgroundTaskScheduler?.Dispose();
            }
        }

        private async System.Threading.Tasks.Task CheckForUpdatesAtStartupAsync()
        {
            try
            {
                var updateService = UpdateService;
                if (updateService == null)
                    return;

                var info = await updateService
                    .CheckForUpdatesAsync()
                    .ConfigureAwait(false);

                if (info == null)
                    return;

                var downloaded = await updateService
                    .DownloadUpdateAsync(info)
                    .ConfigureAwait(false);

                if (downloaded)
                    updateService.ApplyUpdateAndRestart(info);
            }
            catch
            {
                // Ignore update check errors during startup
            }
        }
    }
}
