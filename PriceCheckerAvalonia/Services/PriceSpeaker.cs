using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Platform;
using LibVLCSharp.Shared;

namespace PriceCheckerAvalonia.Services;

// Озвучує ціну, склеюючи записані фрази з Assets/Voice (моно, 16 біт, 22050 Гц)
public static class PriceSpeaker
{
    private const int SampleRate = 22050;
    private const int WavHeaderSize = 44;
    private const int MaxDelayMs = 2000;

    private static readonly object Sync = new();
    private static int _requestId;
    private static MediaPlayer? _player;
    private static Media? _media;
    private static StreamMediaInput? _input;
    private static MemoryStream? _stream;

    // Перший запуск LibVLC триває кілька секунд, тому готуємо його заздалегідь
    public static void Prepare(Action<string> writeDiagnostic) => Task.Run(() =>
    {
        try
        {
            LibVlcRuntime.GetInstance(writeDiagnostic);
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[Voice] {ex}");
        }
    });

    public static void Stop()
    {
        Interlocked.Increment(ref _requestId);
        lock (Sync)
            ReleasePlayback();
    }

    public static void Speak(double price)
    {
        var requestId = Interlocked.Increment(ref _requestId);
        var requestedAt = Environment.TickCount64;
        _ = Task.Run(() =>
        {
            try
            {
                var clips = GetClips(price);
                var wav = clips.Count > 0 ? BuildWav(clips) : null;
                var libVlc = LibVlcRuntime.GetInstance(message => Debug.WriteLine($"[Voice] {message}"));

                lock (Sync)
                {
                    // Поки готували звук, могли відсканувати інший товар
                    if (requestId != Volatile.Read(ref _requestId))
                        return;

                    // Одразу після запуску LibVLC ще завантажується: запізнілу ціну не озвучуємо
                    if (Environment.TickCount64 - requestedAt > MaxDelayMs)
                        return;

                    ReleasePlayback();
                    if (wav == null)
                        return;

                    if (_player == null)
                    {
                        _player = new MediaPlayer(libVlc);
                        _player.EndReached += (_, _) => BackgroundMusic.SetSpeaking(false);
                        _player.EncounteredError += (_, _) => BackgroundMusic.SetSpeaking(false);
                    }

                    _stream = new MemoryStream(wav);
                    _input = new StreamMediaInput(_stream);
                    _media = new Media(libVlc, _input);
                    BackgroundMusic.SetSpeaking(true);
                    if (!_player.Play(_media))
                        BackgroundMusic.SetSpeaking(false);
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[Voice] {ex}");
            }
        });
    }

    private static void ReleasePlayback()
    {
        _player?.Stop();
        BackgroundMusic.SetSpeaking(false);
        _media?.Dispose();
        _input?.Dispose();
        _stream?.Dispose();
        _media = null;
        _input = null;
        _stream = null;
    }

    // g — гривні, k — копійки, t — тисячі, h — сотні; hg і ht — рівні сотні гривень і тисяч
    public static List<string> GetClips(double price)
    {
        var clips = new List<string>();
        if (double.IsNaN(price) || price <= 0 || price >= 1_000_000)
            return clips;

        var total = (int)Math.Round((decimal)price * 100, MidpointRounding.AwayFromZero);
        var thousands = total / 100_000;
        var hryvnias = total / 100 % 1000;
        var kopecks = total % 100;

        AddGroup(clips, thousands, "t", "ht");
        AddGroup(clips, hryvnias, "g", "hg");
        if (thousands > 0 && hryvnias == 0)
            clips.Add("g0");
        if (kopecks > 0)
            clips.Add($"k{kopecks}");
        return clips;
    }

    private static void AddGroup(List<string> clips, int value, string unitClip, string hundredsClip)
    {
        var hundreds = value / 100;
        var rest = value % 100;
        if (hundreds > 0)
            clips.Add(rest == 0 ? $"{hundredsClip}{hundreds}" : $"h{hundreds}");
        if (rest > 0)
            clips.Add($"{unitClip}{rest}");
    }

    public static byte[] BuildWav(IReadOnlyList<string> clips)
    {
        using var pcm = new MemoryStream();
        foreach (var clip in clips)
        {
            using var asset = AssetLoader.Open(new Uri($"avares://PriceCheckerAvalonia/Assets/Voice/{clip}.wav"));
            using var buffer = new MemoryStream();
            asset.CopyTo(buffer);
            pcm.Write(buffer.GetBuffer(), WavHeaderSize, (int)buffer.Length - WavHeaderSize);
        }

        var data = pcm.ToArray();
        using var wav = new MemoryStream();
        using var writer = new BinaryWriter(wav);
        writer.Write(Encoding.ASCII.GetBytes("RIFF"));
        writer.Write(36 + data.Length);
        writer.Write(Encoding.ASCII.GetBytes("WAVEfmt "));
        writer.Write(16);
        writer.Write((short)1);
        writer.Write((short)1);
        writer.Write(SampleRate);
        writer.Write(SampleRate * 2);
        writer.Write((short)2);
        writer.Write((short)16);
        writer.Write(Encoding.ASCII.GetBytes("data"));
        writer.Write(data.Length);
        writer.Write(data);
        return wav.ToArray();
    }
}
