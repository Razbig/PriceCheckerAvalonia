using Avalonia;
using Avalonia.Animation;
using Avalonia.Animation.Easings;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Styling;
using Avalonia.Threading;
using LibVLCSharp.Shared;
using PriceCheckerAvalonia.Controls;
using PriceCheckerAvalonia.ViewModels;
using PriceCheckerAvalonia.Views;
using PriceCheckerAvalonia.Services;
using PriceCheckerAvalonia.Core.Model;
using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace PriceCheckerAvalonia;

public partial class MainWindow : Window
{
    // === Сканер ===
    private readonly StringBuilder _barcodeBuffer = new StringBuilder();
    private DateTime _lastKeyPress = DateTime.MinValue;
    private const int BarcodeTimeoutMs = 70;
    private const int MediaUpdateHours = 3;

    private const int InactivitySeconds = 30;
    private const int VideoInactivitySeconds = 300;
    private const int InactivityPromptSeconds = 20;
    private const int LeftMouseButton = 0x01;
    private string _videoFolder = string.Empty;
    private const string AssistantCardCode = "2020000000020"; // картка асистента, як у 1С
    private bool _assistantAuthenticated;
    private DispatcherTimer? _inactivityTimer;
    private DispatcherTimer? _inactivityPromptTimer;
    private DispatcherTimer? _videoMouseTimer;
    private DispatcherTimer? _mediaUpdateTimer;
    private int _inactivityPromptRemaining;
    private int _mainScreenIdleSeconds;
    private DateTime? _screensaverStartedAt;
    private readonly List<string> _videoFiles = new();
    private MediaContentService? _mediaContentService;
    private CancellationTokenSource? _mediaUpdateCancellation;
    private LibVLC? _libVlc;
    private MediaPlayer? _mediaPlayer;
    private Media? _currentMedia;
    private bool _videoPlaybackUnavailable;
    private int _currentVideoIndex;
    private ContentControl? _frameBeforeError;
    private ContentControl? _frameBeforeManualEntry;
    private IntPtr _xDisplay;
    private UIntPtr _xRootWindow;
    private bool _linuxMouseDetectionUnavailableLogged;
    private SnowfallControl? _snowfall;
    private readonly bool[] _linuxKeyStates = new bool[256];

    public MainWindow()
    {
        InitializeComponent();
        if (Design.IsDesignMode)
            return;

        InitializeRuntime();
    }

    private void InitializeRuntime()
    {
        _videoFolder = MediaStoragePaths.GetVideoFolder();
        _mediaUpdateCancellation = new CancellationTokenSource();
        _snowfall = new SnowfallControl();
        try
        {
            var snowfallEnabled = !string.Equals(
                (Application.Current as App)?.LocalDb?.GetSetting("snowfall_enabled"),
                "false",
                StringComparison.OrdinalIgnoreCase);
            SetSnowfallEnabled(snowfallEnabled);
            BackgroundMusic.SetEnabled(BackgroundMusic.IsEnabledValue(
                (Application.Current as App)?.LocalDb?.GetSetting(BackgroundMusic.SettingKey)));
        }
        catch
        {
            SetSnowfallEnabled(true);
        }

        Grid.SetRowSpan(_snowfall, 2);
        _snowfall[!ZIndexProperty] = new Avalonia.Markup.Xaml.MarkupExtensions.DynamicResourceExtension("SnowZIndex");
        MainRootGrid.Children.Insert(0, _snowfall);

        // Позаду сторінок і карток, щоб не закривати ціну
        var motion = new MagicMotionControl { ZIndex = 3 };
        Grid.SetRowSpan(motion, 2);
        MainRootGrid.Children.Insert(0, motion);

        var newYearMotion = new NewYearMotionControl { ZIndex = 3 };
        Grid.SetRowSpan(newYearMotion, 2);
        MainRootGrid.Children.Insert(0, newYearMotion);
        ManualBarcodeButton.Click += ManualBarcode_Click;

        // PreviewKeyDown → Tunnel KeyDown в Avalonia
        this.AddHandler(
            InputElement.KeyDownEvent,
            MainWindow_PreviewKeyDown,
            RoutingStrategies.Tunnel);

        this.Opened += MainWindow_Opened;
        this.Closed += MainWindow_Closed;
        MainFrame.Content = new MainPage();
        _mediaContentService = new MediaContentService(_videoFolder);

        _inactivityTimer = new DispatcherTimer
        {
            Interval = TimeSpan.FromSeconds(InactivitySeconds)
        };
        _inactivityTimer.Tick += InactivityTimer_Tick;
        _inactivityTimer.Start();

        _inactivityPromptTimer = new DispatcherTimer
        {
            Interval = TimeSpan.FromSeconds(1)
        };
        _inactivityPromptTimer.Tick += InactivityPromptTimer_Tick;

        _videoMouseTimer = new DispatcherTimer
        {
            Interval = TimeSpan.FromMilliseconds(50)
        };
        _videoMouseTimer.Tick += VideoMouseTimer_Tick;

        _mediaUpdateTimer = new DispatcherTimer
        {
            Interval = TimeSpan.FromHours(MediaUpdateHours)
        };
        _mediaUpdateTimer.Tick += (_, _) => _ = UpdateMediaContentAsync();
        _mediaUpdateTimer.Start();

        AddHandler(InputElement.PointerPressedEvent,
            MainWindow_PointerPressed,
            RoutingStrategies.Tunnel);
    }

    private void MainWindow_Opened(object? sender, EventArgs e)
    {
        this.Focus();
        _mediaContentService.WriteDiagnostic($"Main window opened. Media directory: {_videoFolder}.");
        _ = UpdateMediaContentAsync();
        PriceSpeaker.Prepare(_mediaContentService.WriteDiagnostic);
        BackgroundMusic.Start();
    }

    private async Task UpdateMediaContentAsync()
    {
        try
        {
            var files = await _mediaContentService
                .UpdateAsync(_mediaUpdateCancellation.Token)
                .ConfigureAwait(false);

            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                _videoFiles.Clear();
                _videoFiles.AddRange(files);
                _mediaContentService.WriteDiagnostic(
                    $"Main window playlist refreshed: {files.Count} file(s): {string.Join("; ", files)}");

                if (_currentVideoIndex >= _videoFiles.Count)
                    _currentVideoIndex = 0;
            });
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[MediaContent] Update failed: {ex}");
            _mediaContentService.WriteDiagnostic($"Media content update failed: {ex}");
        }
    }

    // ──────────────────────────────────────────────
    // Сканер
    // ──────────────────────────────────────────────

    private void MainWindow_PreviewKeyDown(object? sender, KeyEventArgs e)
    {
        if (InactivityPromptOverlay.IsVisible)
        {
            e.Handled = true;
            return;
        }

        ResetInactivityTimer();

        if (ManualBarcodeFrame.IsVisible || StoreSelectorFrame.IsVisible)
            return;

        var settingsShortcut = e.Key == Key.N &&
            (e.KeyModifiers & (KeyModifiers.Control | KeyModifiers.Shift)) ==
            (KeyModifiers.Control | KeyModifiers.Shift);
        if (settingsShortcut)
        {
            e.Handled = true;
            if (!SettingsFrame.IsVisible)
                OpenSettings();
            return;
        }

        if (VideoOverlay.IsVisible)
        {
            if (OperatingSystem.IsLinux() && _xDisplay != IntPtr.Zero)
            {
                e.Handled = true;
                return;
            }

            HideVideo();
        }

        var now = DateTime.Now;
        _lastKeyPress = now;

        if (e.Key == Key.Enter && AssistantLoginFrame.Content is AssistantLogin assistantLogin)
        {
            var pinCode = assistantLogin.PinCode;
            if (!string.IsNullOrWhiteSpace(pinCode))
            {
                assistantLogin.ClearPinCode();
                _barcodeBuffer.Clear();
                e.Handled = true;
                ProcessBarcode(pinCode);
                return;
            }
        }

        // Enter — штрихкод готовий
        if (e.Key == Key.Enter)
        {
            if (_barcodeBuffer.Length > 4)
            {
                string barcode = _barcodeBuffer.ToString().Trim();
                _barcodeBuffer.Clear();
                e.Handled = true;
                ProcessBarcode(barcode);
                return;
            }
            else
            {
                _barcodeBuffer.Clear();
            }
        }

        char? ch = GetCharFromKey(e);
        if (ch.HasValue)
            _barcodeBuffer.Append(ch.Value);
    }

    private void MainWindow_PointerPressed(object? sender, PointerEventArgs e)
    {
        ResetInactivityTimer();
    }

    private void ResetInactivityTimer()
    {
        if (InactivityPromptOverlay.IsVisible || VideoOverlay.IsVisible)
            return;

        _mainScreenIdleSeconds = 0;
        _inactivityTimer.Stop();
        _inactivityTimer.Start();
    }

    private void InactivityTimer_Tick(object? sender, EventArgs e)
    {
        _inactivityTimer.Stop();

        if (VideoOverlay.IsVisible)
            return;

        if (IsMainScanFrameVisible())
        {
            _mainScreenIdleSeconds += InactivitySeconds;
            if (_mainScreenIdleSeconds >= VideoInactivitySeconds)
                ShowNextVideo();

            if (VideoOverlay.IsVisible)
                _screensaverStartedAt = DateTime.UtcNow;
            else
                _inactivityTimer.Start();
            return;
        }

        ShowInactivityPrompt();
    }

    private bool IsMainScanFrameVisible()
        => MainFrame.IsVisible &&
           !AssistantLoginFrame.IsVisible &&
           !ProductInfoFrame.IsVisible &&
           !ProductNotFoundFrame.IsVisible &&
           !SettingsFrame.IsVisible &&
           !ManualBarcodeFrame.IsVisible &&
           !StoreSelectorFrame.IsVisible &&
           !AssistantPinErrorFrame.IsVisible;

    private void ShowInactivityPrompt()
    {
        TakeInactivitySnapshot();
        _inactivityTimer.Stop();
        _inactivityPromptRemaining = InactivityPromptSeconds;
        UpdateInactivityPrompt();
        InactivityPromptOverlay.IsVisible = true;
        _inactivityPromptTimer.Start();
    }

    private void InactivityPromptTimer_Tick(object? sender, EventArgs e)
    {
        _inactivityPromptRemaining--;
        UpdateInactivityPrompt();

        if (_inactivityPromptRemaining <= 0)
            ExitInactivityPrompt();
    }

    private void UpdateInactivityPrompt()
    {
        var seconds = Math.Max(0, _inactivityPromptRemaining);
        InactivityCountdown.Text = TimeSpan.FromSeconds(seconds).ToString(@"mm\:ss");
        InactivityProgress.Width = 720 * seconds / InactivityPromptSeconds;

        var color = seconds <= 10
            ? new SolidColorBrush(Color.Parse("#ED0015"))
            : ThemeBrush(seconds <= 15 ? "ColorCountdown" : "ColorAccent");
        var trackColor = seconds <= 10
            ? new SolidColorBrush(Color.Parse("#FFE5E8"))
            : ThemeBrush(seconds <= 15 ? "ColorCountdownLight" : "ColorAccentLight");

        InactivityCountdown.Foreground = color;
        InactivityProgress.Background = color;
        InactivityProgressTrack.Background = trackColor;
    }

    private IBrush? ThemeBrush(string key) => this.FindResource(key) as IBrush;

    private void InactivityYes_Click(object? sender, RoutedEventArgs e)
    {
        CloseInactivityPrompt();
        ResetInactivityTimer();
    }

    private void InactivityExit_Click(object? sender, RoutedEventArgs e)
        => ExitInactivityPrompt();

    private void CloseInactivityPrompt()
    {
        _inactivityPromptTimer.Stop();
        InactivityPromptOverlay.IsVisible = false;
        InactivitySnapshot.Source = null;
    }

    private void ExitInactivityPrompt()
    {
        LogAssistantExit();
        CloseInactivityPrompt();
        HideBlurDialog();
        ShowFrame(MainFrame);
        AssistantPinErrorFrame.IsVisible = false;
        MainFrame.Content = new MainPage();
        ProductInfoFrame.Content = null;
        ProductNotFoundFrame.Content = null;
        ManualBarcodeFrame.Content = null;
        StoreSelectorFrame.Content = null;
        AssistantLoginFrame.Content = null;
        SettingsFrame.Content = null;
        _frameBeforeError = null;
        _frameBeforeManualEntry = null;
        _barcodeBuffer.Clear();

        CloseAssistantButton.IsVisible = false;
        OpenAssistantButton.IsVisible = true;
        SettingsButton.IsVisible = false;
        ManualBarcodeButton.IsVisible = true;

        ResetInactivityTimer();
    }

    private void ShowNextVideo()
    {
        if (_videoPlaybackUnavailable)
            return;

        if (!Directory.Exists(_videoFolder))
        {
            System.Diagnostics.Debug.WriteLine($"[Video] Directory does not exist: {_videoFolder}");
            _mediaContentService.WriteDiagnostic($"Playback skipped: directory does not exist: {_videoFolder}.");
            return;
        }

        // Під час оновлення файл міг бути видалений
        _videoFiles.RemoveAll(path => !System.IO.File.Exists(path));
        if (_currentVideoIndex >= _videoFiles.Count)
            _currentVideoIndex = 0;

        if (_videoFiles.Count == 0)
        {
            _videoFiles.AddRange(Directory.EnumerateFiles(_videoFolder)
                .Where(IsVideoFile)
                .OrderBy(path => Path.GetFileName(path), StringComparer.OrdinalIgnoreCase));
        }

        if (_videoFiles.Count == 0)
        {
            System.Diagnostics.Debug.WriteLine($"[Video] No video files found in: {_videoFolder}");
            _mediaContentService.WriteDiagnostic($"Playback skipped: no video files found in {_videoFolder}.");
            return;
        }

        try
        {
            EnsureLibVlcInitialized();
            var libVlc = _libVlc!;
            _mediaPlayer ??= new MediaPlayer(libVlc);
            _mediaPlayer.EndReached -= MediaPlayer_EndReached;
            _mediaPlayer.EndReached += MediaPlayer_EndReached;
            _mediaPlayer.EncounteredError -= MediaPlayer_EncounteredError;
            _mediaPlayer.EncounteredError += MediaPlayer_EncounteredError;
            VideoView.MediaPlayer = _mediaPlayer;

            _currentMedia?.Dispose();
            _currentMedia = new Media(libVlc, _videoFiles[_currentVideoIndex], FromType.FromPath);
            _mediaContentService.WriteDiagnostic($"Starting playback: {_videoFiles[_currentVideoIndex]}.");
            _currentVideoIndex = (_currentVideoIndex + 1) % _videoFiles.Count;
            VideoOverlay.IsVisible = true;
            BackgroundMusic.SetVideoPlaying(true);
            _videoMouseTimer.Start();
            var playbackStarted = _mediaPlayer.Play(_currentMedia);
            _mediaContentService.WriteDiagnostic($"LibVLC Play returned {playbackStarted}.");
            if (!playbackStarted)
            {
                System.Diagnostics.Debug.WriteLine($"[Video] LibVLC failed to play: {_currentMedia.Mrl}");
                HideVideo();
            }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[Video] Playback failed: {ex}");
            _mediaContentService.WriteDiagnostic($"Playback failed: {ex}");
            HideVideo();
        }
    }

    private void EnsureLibVlcInitialized()
    {
        if (_libVlc != null)
            return;

        try
        {
            _libVlc = LibVlcRuntime.GetInstance(_mediaContentService.WriteDiagnostic);
        }
        catch
        {
            _videoPlaybackUnavailable = true;
            throw;
        }
    }

    private static bool IsVideoFile(string path)
    {
        var extension = Path.GetExtension(path);
        return extension.Equals(".mp4", StringComparison.OrdinalIgnoreCase) ||
               extension.Equals(".avi", StringComparison.OrdinalIgnoreCase) ||
               extension.Equals(".mkv", StringComparison.OrdinalIgnoreCase) ||
               extension.Equals(".mov", StringComparison.OrdinalIgnoreCase) ||
               extension.Equals(".wmv", StringComparison.OrdinalIgnoreCase);
    }

    private void MediaPlayer_EndReached(object? sender, EventArgs e)
    {
        _mediaContentService.WriteDiagnostic("Video playback ended.");
        Dispatcher.UIThread.Post(ShowNextVideo);
    }

    private void MediaPlayer_EncounteredError(object? sender, EventArgs e)
    {
        _mediaContentService.WriteDiagnostic(
            $"LibVLC encountered a playback error. Media: {_currentMedia?.Mrl ?? "unknown"}.");
    }

    private void VideoOverlay_PointerPressed(object? sender, PointerPressedEventArgs e)
    {
        HideVideo();
        e.Handled = true;
    }

    private void VideoMouseTimer_Tick(object? sender, EventArgs e)
    {
        if (!VideoOverlay.IsVisible)
        {
            _videoMouseTimer.Stop();
            return;
        }

        if (OperatingSystem.IsWindows() &&
            (GetAsyncKeyState(LeftMouseButton) & 0x8000) != 0)
        {
            HideVideo();
            return;
        }

        if (OperatingSystem.IsLinux() && IsLinuxLeftMouseButtonDown())
        {
            HideVideo();
            return;
        }

        if (OperatingSystem.IsLinux())
            PollLinuxKeyboard();
    }

    private void PollLinuxKeyboard()
    {
        if (_xDisplay == IntPtr.Zero)
            return;

        var keyMap = new byte[32];
        if (XQueryKeymap(_xDisplay, keyMap) == IntPtr.Zero)
            return;

        for (var keyCode = 8; keyCode < 256; keyCode++)
        {
            var isDown = (keyMap[keyCode >> 3] & (1 << (keyCode & 7))) != 0;
            if (isDown && !_linuxKeyStates[keyCode])
                HandleLinuxKeyPress(keyCode, IsLinuxShiftDown(keyMap));

            _linuxKeyStates[keyCode] = isDown;
            if (!VideoOverlay.IsVisible)
                return;
        }
    }

    // 50 і 62 — стандартні коди лівого та правого Shift в X11
    private static bool IsLinuxShiftDown(byte[] keyMap)
        => (keyMap[50 >> 3] & (1 << (50 & 7))) != 0 ||
           (keyMap[62 >> 3] & (1 << (62 & 7))) != 0;

    private void HandleLinuxKeyPress(int keyCode, bool isShift)
    {
        var keySym = XkbKeycodeToKeysym(_xDisplay, (byte)keyCode, 0, 0).ToUInt64();
        if (keySym == 0xff0d || keySym == 0xff8d)
        {
            var barcode = _barcodeBuffer.ToString().Trim();
            _barcodeBuffer.Clear();
            if (barcode.Length > 4)
                ProcessBarcode(barcode);

            HideVideo();
            return;
        }

        // 0x6d6 — "ж" в українській розкладці
        if (!isShift && (keySym == ';' || keySym == 0x6d6))
        {
            _barcodeBuffer.Append(';');
        }
        else if (isShift && keySym == '4')
        {
            _barcodeBuffer.Append('$');
        }
        else if (keySym >= '0' && keySym <= '9')
        {
            _barcodeBuffer.Append((char)keySym);
        }
        else if (keySym >= 'a' && keySym <= 'z')
        {
            _barcodeBuffer.Append(char.ToUpperInvariant((char)keySym));
        }
        else if (keySym >= 'A' && keySym <= 'Z')
        {
            _barcodeBuffer.Append((char)keySym);
        }
        else if (keySym >= 0xffb0 && keySym <= 0xffb9)
        {
            _barcodeBuffer.Append((char)('0' + keySym - 0xffb0));
        }
    }

    private bool IsLinuxLeftMouseButtonDown()
    {
        try
        {
            if (_xDisplay == IntPtr.Zero)
            {
                _xDisplay = XOpenDisplay(IntPtr.Zero);
                if (_xDisplay == IntPtr.Zero)
                {
                    if (!_linuxMouseDetectionUnavailableLogged)
                    {
                        _mediaContentService.WriteDiagnostic(
                            "Linux mouse polling unavailable: XOpenDisplay returned null.");
                        _linuxMouseDetectionUnavailableLogged = true;
                    }

                    return false;
                }

                _xRootWindow = XRootWindow(_xDisplay, XDefaultScreen(_xDisplay));
            }

            var querySucceeded = XQueryPointer(
                _xDisplay,
                _xRootWindow,
                out _,
                out _,
                out _,
                out _,
                out _,
                out _,
                out var pointerMask);

            return querySucceeded != 0 && (pointerMask & (1u << 8)) != 0;
        }
        catch (Exception ex)
        {
            if (!_linuxMouseDetectionUnavailableLogged)
            {
                _mediaContentService.WriteDiagnostic($"Linux mouse polling failed: {ex}");
                _linuxMouseDetectionUnavailableLogged = true;
            }

            return false;
        }
    }

    private void HideVideo()
    {
        if (!VideoOverlay.IsVisible)
            return;

        _videoMouseTimer.Stop();
        VideoOverlay.IsVisible = false;
        BackgroundMusic.SetVideoPlaying(false);
        if (_screensaverStartedAt is { } startedAt)
        {
            _screensaverStartedAt = null;
            EventLog.Write(EventLog.App, "Зупинка скрінсейвера, час роботи сек",
                number: Math.Round((DateTime.UtcNow - startedAt).TotalSeconds));
        }

        ResetInactivityTimer();

        var mediaPlayer = _mediaPlayer;
        if (mediaPlayer != null)
        {
            _ = Task.Run(() =>
            {
                try
                {
                    mediaPlayer.Stop();
                }
                catch
                {
                    // VLC may already be shutting down after the video surface is hidden.
                }
            });
        }
    }

    private void MainWindow_Closed(object? sender, EventArgs e)
    {
        _inactivityTimer.Stop();
        _inactivityPromptTimer.Stop();
        _mediaUpdateTimer?.Stop();
        _mediaPlayer?.Stop();
        _currentMedia?.Dispose();
        _mediaPlayer?.Dispose();
        PriceSpeaker.Stop();
        BackgroundMusic.Shutdown();
        _libVlc?.Dispose();
        if (_xDisplay != IntPtr.Zero)
        {
            XCloseDisplay(_xDisplay);
            _xDisplay = IntPtr.Zero;
        }
        _mediaUpdateCancellation.Cancel();
        _mediaUpdateCancellation.Dispose();
    }

    [DllImport("user32.dll")]
    private static extern short GetAsyncKeyState(int virtualKey);

    [DllImport("libX11.so.6")]
    private static extern IntPtr XOpenDisplay(IntPtr displayName);

    [DllImport("libX11.so.6")]
    private static extern int XDefaultScreen(IntPtr display);

    [DllImport("libX11.so.6")]
    private static extern UIntPtr XRootWindow(IntPtr display, int screenNumber);

    [DllImport("libX11.so.6")]
    private static extern int XQueryPointer(
        IntPtr display,
        UIntPtr window,
        out UIntPtr rootWindow,
        out UIntPtr childWindow,
        out int rootX,
        out int rootY,
        out int windowX,
        out int windowY,
        out uint mask);

    [DllImport("libX11.so.6")]
    private static extern IntPtr XQueryKeymap(IntPtr display, [Out] byte[] keysReturn);

    [DllImport("libX11.so.6")]
    private static extern UIntPtr XkbKeycodeToKeysym(IntPtr display, byte keyCode, int group, int level);

    [DllImport("libX11.so.6")]
    private static extern int XCloseDisplay(IntPtr display);

    private static char? GetCharFromKey(KeyEventArgs e)
    {
        var key = e.Key;
        var isShift = e.KeyModifiers.HasFlag(KeyModifiers.Shift);

        // Роздільники в кодах цінників; "ж" — це ";" в українській розкладці
        if (e.KeySymbol is ";" or "ж" || (key == Key.OemSemicolon && !isShift))
            return ';';
        if (e.KeySymbol == "$" || (key == Key.D4 && isShift))
            return '$';

        if (key >= Key.D0 && key <= Key.D9)
            return (char)('0' + (key - Key.D0));

        if (key >= Key.NumPad0 && key <= Key.NumPad9)
            return (char)('0' + (key - Key.NumPad0));

        if (key >= Key.A && key <= Key.Z)
            return char.ToUpper(key.ToString()[0]);

        // Key.Return не існує в Avalonia — тільки Key.Enter
        if (key == Key.OemMinus || key == Key.Subtract) return '-';
        if (key == Key.OemPeriod || key == Key.Decimal) return '.';
        if (key == Key.OemPlus || key == Key.Add) return '+';

        return null;
    }

    // Числове значення: 1 — прийнято, 0 — відхилено. Коротший код — пінкод, його цифри не зберігаємо
    private static void LogAssistantLogin(string code, bool accepted)
    {
        var isCard = code.Length > 4;
        EventLog.Write(EventLog.Assistant,
            isCard ? "Проскановано картку асистента" : "Введено пінкод",
            isCard ? code : null,
            accepted ? 1 : 0);
    }

    private void LogAssistantExit()
    {
        if (!_assistantAuthenticated)
            return;

        _assistantAuthenticated = false;
        EventLog.Write(EventLog.Assistant, "Меню асистента Вихід");
    }

    private void ProcessBarcode(string barcode)
    {
        if (AssistantLoginFrame.Content is AssistantPrint assistantPrint &&
            assistantPrint.DataContext is AssistantPrintViewModel printViewModel)
        {
            var product = (Application.Current as App)?.LocalDb?.FindByScannedCode(barcode);
            if (product != null)
            {
                EventLog.Write(EventLog.Assistant, "Проскановано товар для друку", barcode, product.Price);
                printViewModel.AddProduct(product);
            }
            else
            {
                EventLog.Write(EventLog.Assistant, "Товар не знайдено", barcode);
                ShowErrorPopup();
            }

            return;
        }

        if (AssistantLoginFrame.IsVisible && barcode is ("1234" or AssistantCardCode))
        {
            LogAssistantLogin(barcode, true);
            EventLog.Write(EventLog.Assistant, "Меню асистента Вхід");
            _assistantAuthenticated = true;
            SettingsButton.IsVisible = true;
            OpenAssistantPrint();
            return;
        }

        if (AssistantLoginFrame.IsVisible)
        {
            LogAssistantLogin(barcode, false);
            ShowErrorPopup(
                "Помилка ідентифікації асистента",
                "Спробуйте ще раз",
                isAssistantError: true);
            return;
        }

        var mainProduct = (Application.Current as App)?.LocalDb?.FindByScannedCode(barcode);
        if (mainProduct != null)
        {
            EventLog.Write(EventLog.Customer, "Проскановано товар", barcode, mainProduct.Price);
            ShowProductInfo(mainProduct);
        }
        else
        {
            EventLog.Write(EventLog.Customer, "Товар не знайдено", barcode);
            ShowErrorPopup();
        }

        return;
    }

    private void ProcessSelectedProduct(Product product)
    {
        if (AssistantLoginFrame.Content is AssistantPrint assistantPrint &&
            assistantPrint.DataContext is AssistantPrintViewModel printViewModel)
        {
            EventLog.Write(EventLog.Assistant, "Обрано товар з пошуку", product.Barcode, product.Price);
            printViewModel.AddProduct(product);
            return;
        }

        EventLog.Write(EventLog.Customer, "Обрано товар з пошуку", product.Barcode, product.Price);
        ShowProductInfo(product);
    }

    private void ShowProductInfo(Product product)
    {
        var productInfo = new ProductInfo();
        productInfo.SetProduct(product);
        ProductInfoFrame.Content = productInfo;
        ShowFrame(ProductInfoFrame);

        PriceSpeaker.Speak(product.Price);
    }

    private void OpenAssistantPrint()
    {
        AssistantLoginFrame.Width = double.NaN;
        AssistantLoginFrame.Height = double.NaN;
        AssistantLoginFrame.HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Stretch;
        AssistantLoginFrame.VerticalAlignment = Avalonia.Layout.VerticalAlignment.Stretch;

        var printViewModel = new AssistantPrintViewModel();

        AssistantLoginFrame.Content = new AssistantPrint
        {
            DataContext = printViewModel
        };
    }

    // ──────────────────────────────────────────────
    // Публічні методи
    // ──────────────────────────────────────────────

    public void ShowErrorPopup(
        string title = "Товар не знайдено",
        string message = "Спробуйте ще раз або зверніться до співробітника",
        bool isAssistantError = false)
    {
        if (!ProductNotFoundFrame.IsVisible)
        {
            _frameBeforeError = new[]
            {
                MainFrame,
                AssistantLoginFrame,
                ProductInfoFrame,
                SettingsFrame
            }.FirstOrDefault(frame => frame.IsVisible) ?? MainFrame;
        }

        TakeBlurSnapshot();
        ShowFrame(ProductNotFoundFrame);
        BlurOverlay.IsVisible = true;
        ProductNotFoundFrame.Content = new ProductNotFound(title, message, isAssistantError);
    }

    public void CloseErrorPopup()
    {
        ProductNotFoundFrame.IsVisible = false;
        HideBlurDialog();
        ShowFrame(_frameBeforeError ?? MainFrame);
        _frameBeforeError = null;
    }

    public void HideBlurDialog()
    {
        BlurOverlay.IsVisible = false;
        BlurredSnapshot.Source = null;
    }

    // Покажемо попап успішного друку
    public void ShowPrintSuccess(
        string title = "Цінники успішно відправлено на друк.",
        string message = "Після завершення друку, вийдіть з кабінету асистента")
    {
        // Пам'ятаємо звідки відкрито, щоб при закритті не повертатися назад автоматично
        if (!ProductNotFoundFrame.IsVisible)
        {
            _frameBeforeError = new[]
            {
                MainFrame,
                AssistantLoginFrame,
                ProductInfoFrame,
                SettingsFrame
            }.FirstOrDefault(frame => frame.IsVisible) ?? MainFrame;
        }

        TakeBlurSnapshot();
        ShowFrame(ProductNotFoundFrame);
        BlurOverlay.IsVisible = true;
        ProductNotFoundFrame.Content = new AssistantPrintSuccess(title, message);
    }

    // Закрити кабінет асистента та повернутися на головний екран
    public void CloseAssistant()
    {
        HideBlurDialog();
        LogAssistantExit();
        // Закриваємо фрейм асистента
        AssistantLoginFrame.IsVisible = false;
        AssistantLoginFrame.Content = null;

        // Якщо був відкритий попап успіху — сховаємо його
        ProductNotFoundFrame.IsVisible = false;

        ShowFrame(MainFrame);

        CloseAssistantButton.IsVisible = false;
        OpenAssistantButton.IsVisible = true;
        SettingsButton.IsVisible = false;
        ManualBarcodeButton.IsVisible = true;
    }

    public void SetMainFrameVisible(bool visible)
    {
        MainFrame.IsVisible = visible;
    }

    public void SetSnowfallEnabled(bool enabled)
    {
        if (_snowfall == null)
            return;

        _snowfall.IsSnowfallEnabled = enabled;
        _snowfall.IsVisible = enabled;
    }

    public void NavigateToPage(Control page)
    {
        MainFrame.Content = page;
        MainFrame.IsVisible = true;
    }

    public void NavigateFrame(ContentControl targetFrame, Control page)
    {
        if (targetFrame == null) return;
        targetFrame.Content = page;
        targetFrame.IsVisible = true;
    }

    // ──────────────────────────────────────────────
    // Обробники кліків
    // ──────────────────────────────────────────────

    private void OpenAssistant_Click(object? sender, RoutedEventArgs e)
    {
        OpenAssistantLogin();
    }

    private void OpenAssistantLogin()
    {
        TakeBlurSnapshot();
        ShowFrame(AssistantLoginFrame);
        AssistantLoginFrame.Width = 1200;
        AssistantLoginFrame.Height = 750;
        AssistantLoginFrame.HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Center;
        AssistantLoginFrame.VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center;
        var assistantLogin = new AssistantLogin();
        assistantLogin.PinSubmitted += AssistantLogin_PinSubmitted;
        AssistantLoginFrame.Content = assistantLogin;

        CloseAssistantButton.IsVisible = true;
        OpenAssistantButton.IsVisible = false;
        _assistantAuthenticated = false;
        SettingsButton.IsVisible = false;
    }

    private void AssistantLogin_PinSubmitted(string pinCode)
    {
        if (AssistantLoginFrame.Content is AssistantLogin assistantLogin)
            assistantLogin.ClearPinCode();

        _barcodeBuffer.Clear();
        ProcessBarcode(pinCode);
    }

    private void CloseAssistantLogin_Click(object? sender, RoutedEventArgs e)
    {
        CloseAssistant();
    }

    private void ManualBarcode_Click(object? sender, RoutedEventArgs e)
    {
        if (VideoOverlay.IsVisible)
            HideVideo();

        _frameBeforeManualEntry = new[]
        {
            MainFrame,
            AssistantLoginFrame,
            ProductInfoFrame,
            SettingsFrame
        }.FirstOrDefault(frame => frame.IsVisible) ?? MainFrame;

        TakeBlurSnapshot();
        var entry = new ManualBarcodeEntry((Application.Current as App)?.LocalDb);
        entry.ProductSelected += product =>
        {
            CloseManualBarcodeEntry();
            _barcodeBuffer.Clear();
            ProcessSelectedProduct(product);
        };
        entry.CodeSubmitted += code =>
        {
            CloseManualBarcodeEntry();
            _barcodeBuffer.Clear();
            ProcessBarcode(code);
        };
        entry.Cancelled += CloseManualBarcodeEntry;
        ManualBarcodeFrame.Content = entry;
        ShowFrame(ManualBarcodeFrame);
        BlurOverlay.IsVisible = true;
        entry.FocusInput();
    }

    private void CloseManualBarcodeEntry()
    {
        ManualBarcodeFrame.IsVisible = false;
        HideBlurDialog();
        ShowFrame(_frameBeforeManualEntry ?? MainFrame);
        _frameBeforeManualEntry = null;
    }

    private void SettingsButton_Click(object? sender, RoutedEventArgs e)
    {
        if (!_assistantAuthenticated)
            return;

        OpenSettings();
    }

    private void OpenSettings()
    {
        var settings = new Settings();
        settings.StoreSelectionRequested += OpenStoreSelector;
        SettingsFrame.Content = settings;
        ShowFrame(SettingsFrame);
        CloseAssistantButton.IsVisible = true;
        OpenAssistantButton.IsVisible = false;
    }

    private void OpenStoreSelector(StoreSelectorView selector)
    {
        if (VideoOverlay.IsVisible)
            HideVideo();

        TakeBlurSnapshot();
        selector.StoreChosen += CloseStoreSelector;
        selector.Cancelled += CloseStoreSelector;
        StoreSelectorFrame.Content = selector;
        ShowFrame(StoreSelectorFrame);
        BlurOverlay.IsVisible = true;
    }

    private void CloseStoreSelector()
    {
        StoreSelectorFrame.Content = null;
        HideBlurDialog();
        ShowFrame(SettingsFrame);
    }

    // ──────────────────────────────────────────────
    // Анімації (FadeIn / FadeOut)
    // ──────────────────────────────────────────────

    private void ShowFrame(Control frameToShow)
    {
        Control[] allFrames =
        {
            MainFrame,
            ProductNotFoundFrame,
            AssistantLoginFrame,
            ProductInfoFrame,
            SettingsFrame,
            ManualBarcodeFrame,
            StoreSelectorFrame,
            AssistantPinErrorFrame
        };

        foreach (var frame in allFrames)
        {
            if (frame == frameToShow)
            {
                frame.IsVisible = true;
                //_ = AnimateFadeIn(frame);
            }
            else
            {
                frame.IsVisible = false;
                //_ = AnimateFadeOut(frame);
            }
        }
    }

    private async Task AnimateFadeIn(Control element)
    {
        element.Opacity = 0;
        element.IsVisible = true;

        var animation = new Animation
        {
            Duration = TimeSpan.FromMilliseconds(500),
            Easing = new CubicEaseOut(),
            Children =
            {
                new KeyFrame
                {
                    Cue = new Cue(0d),
                    Setters = { new Setter(OpacityProperty, 0d) }
                },
                new KeyFrame
                {
                    Cue = new Cue(1d),
                    Setters = { new Setter(OpacityProperty, 1d) }
                }
            }
        };

        await animation.RunAsync(element);
    }

    private async Task AnimateFadeOut(Control element)
    {
        if (!element.IsVisible) return;

        var animation = new Animation
        {
            Duration = TimeSpan.FromMilliseconds(200),
            Easing = new CubicEaseIn(),
            Children =
            {
                new KeyFrame
                {
                    Cue = new Cue(0d),
                    Setters = { new Setter(OpacityProperty, 1d) }
                },
                new KeyFrame
                {
                    Cue = new Cue(1d),
                    Setters = { new Setter(OpacityProperty, 0d) }
                }
            }
        };

        await animation.RunAsync(element);
        element.IsVisible = false;
        element.Opacity = 1; // скидаємо для наступного разу
    }

    // ──────────────────────────────────────────────
    // Приватні допоміжні методи
    // ──────────────────────────────────────────────

    private void TakeInactivitySnapshot()
    {
        var width = MainRootGrid.Bounds.Width;
        var height = MainRootGrid.Bounds.Height;
        if (width <= 0 || height <= 0)
            return;

        var bitmap = new RenderTargetBitmap(new PixelSize((int)width, (int)height));
        var snowfallWasVisible = _snowfall.IsVisible;
        var blurWasVisible = BlurOverlay.IsVisible;
        _snowfall.IsVisible = false;
        BlurOverlay.IsVisible = false;
        try
        {
            bitmap.Render(MainRootGrid);
        }
        finally
        {
            _snowfall.IsVisible = snowfallWasVisible;
            BlurOverlay.IsVisible = blurWasVisible;
        }

        InactivitySnapshot.Source = bitmap;
    }

    private void TakeBlurSnapshot()
    {
        double width = MainRootGrid.Bounds.Width;
        double height = MainRootGrid.Bounds.Height;

        if (width > 0 && height > 0)
        {
            var bmp = new RenderTargetBitmap(
                new PixelSize((int)width, (int)height));

            _snowfall.IsVisible = false;
            try
            {
                bmp.Render(MainRootGrid);
            }
            finally
            {
                _snowfall.IsVisible = true;
            }

            BlurredSnapshot.Source = bmp;
        }
    }
}
