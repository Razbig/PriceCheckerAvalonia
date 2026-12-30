using System;
using System.Diagnostics;
using System.IO;
using System.Threading.Tasks;
using Avalonia.Platform;
using LibVLCSharp.Shared;

namespace PriceCheckerAvalonia.Services;

// Фонова музика теми «Новий рік». Замовкає, поки звучить ціна або йде відео.
// Гучність окремо не змінюємо: у LibVLC на Windows вона спільна з голосом, тому сам запис тихий
public static class BackgroundMusic
{
    public const string SettingKey = "music_enabled";

    private static readonly object Sync = new();
    private static volatile bool _started;
    private static volatile bool _enabled = true;
    private static volatile bool _isNewYear;
    private static volatile bool _videoPlaying;
    private static volatile bool _speaking;
    private static MediaPlayer? _player;
    private static Media? _media;
    private static StreamMediaInput? _input;
    private static MemoryStream? _stream;

    public static bool IsEnabledValue(string? value) =>
        !string.Equals(value, "false", StringComparison.OrdinalIgnoreCase);

    // Вікно відкрите: до цього LibVLC не чіпаємо
    public static void Start()
    {
        _started = true;
        Update();
    }

    public static void SetDesign(string design)
    {
        _isNewYear = design == BrandTheme.NewYear;
        Update();
    }

    public static void SetEnabled(bool enabled)
    {
        _enabled = enabled;
        Update();
    }

    public static void SetVideoPlaying(bool playing)
    {
        _videoPlaying = playing;
        Update();
    }

    public static void SetSpeaking(bool speaking)
    {
        _speaking = speaking;
        Update();
    }

    public static void Shutdown()
    {
        _started = false;
        lock (Sync)
            Release();
    }

    // Плеєром керуємо лише з фонового потоку: виклик може прийти з події самого LibVLC
    private static void Update()
    {
        if (!_started)
            return;

        Task.Run(() =>
        {
            try
            {
                lock (Sync)
                    Apply();
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[Music] {ex}");
            }
        });
    }

    private static void Apply()
    {
        if (!_started || !_enabled || !_isNewYear)
        {
            Release();
            return;
        }

        var pause = _videoPlaying || _speaking;
        if (_player == null)
        {
            if (!pause)
                Play();
            return;
        }

        _player.SetPause(pause);
    }

    private static void Play()
    {
        var libVlc = LibVlcRuntime.GetInstance(message => Debug.WriteLine($"[Music] {message}"));
        using (var asset = AssetLoader.Open(new Uri("avares://PriceCheckerAvalonia/Assets/Music/NewYear.ogg")))
        {
            _stream = new MemoryStream();
            asset.CopyTo(_stream);
            _stream.Position = 0;
        }

        _input = new StreamMediaInput(_stream);
        _media = new Media(libVlc, _input);
        var player = new MediaPlayer(libVlc);
        player.EndReached += (_, _) => Restart(player);
        _player = player;
        _player.Play(_media);
    }

    // Мелодія скінчилася — граємо спочатку. Вбудований повтор LibVLC не вміє перемотувати потік
    private static void Restart(MediaPlayer endedPlayer) => Task.Run(() =>
    {
        try
        {
            lock (Sync)
            {
                if (!ReferenceEquals(endedPlayer, _player))
                    return;

                Release();
                Apply();
            }
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[Music] {ex}");
        }
    });

    private static void Release()
    {
        _player?.Stop();
        _player?.Dispose();
        _media?.Dispose();
        _input?.Dispose();
        _stream?.Dispose();
        _player = null;
        _media = null;
        _input = null;
        _stream = null;
    }
}
