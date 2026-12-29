using System;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text.RegularExpressions;

namespace PriceCheckerAvalonia.Services;

// Гучність усього пристрою, 0–100
public static class SystemVolume
{
    // null — немає звукового пристрою або він недоступний
    public static int? Get()
    {
        try
        {
            if (OperatingSystem.IsWindows())
                return GetWindows();
            if (OperatingSystem.IsLinux())
                return GetLinux();
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[Volume] Get failed: {ex.Message}");
        }

        return null;
    }

    public static bool Set(int volume)
    {
        volume = Math.Clamp(volume, 0, 100);
        try
        {
            if (OperatingSystem.IsWindows())
            {
                SetWindows(volume);
                return true;
            }

            return OperatingSystem.IsLinux() && SetLinux(volume);
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[Volume] Set failed: {ex.Message}");
            return false;
        }
    }

    [SupportedOSPlatform("windows")]
    private static int GetWindows()
    {
        var endpoint = OpenEndpoint();
        endpoint.GetMute(out var muted);
        endpoint.GetMasterVolumeLevelScalar(out var level);
        return muted ? 0 : (int)Math.Round(level * 100);
    }

    [SupportedOSPlatform("windows")]
    private static void SetWindows(int volume)
    {
        var endpoint = OpenEndpoint();
        var context = Guid.Empty;
        endpoint.SetMasterVolumeLevelScalar(volume / 100f, ref context);
        endpoint.SetMute(volume == 0, ref context);
    }

    [SupportedOSPlatform("windows")]
    private static IAudioEndpointVolume OpenEndpoint()
    {
        var type = Type.GetTypeFromCLSID(new Guid("BCDE0395-E52F-467C-8E3D-C4579291692E"), true)!;
        var enumerator = (IMMDeviceEnumerator)Activator.CreateInstance(type)!;
        enumerator.GetDefaultAudioEndpoint(0, 1, out var device); // eRender, eMultimedia
        var id = typeof(IAudioEndpointVolume).GUID;
        device.Activate(ref id, 23, IntPtr.Zero, out var endpoint); // CLSCTX_ALL
        return (IAudioEndpointVolume)endpoint;
    }

    private static int? GetLinux()
    {
        var output = Run("pactl", "get-sink-volume", "@DEFAULT_SINK@");
        if (output != null)
        {
            if (Run("pactl", "get-sink-mute", "@DEFAULT_SINK@")?.Contains("yes") == true)
                return 0;
        }
        else
        {
            output = Run("amixer", "sget", "Master");
            if (output?.Contains("[off]") == true)
                return 0;
        }

        var match = Regex.Match(output ?? string.Empty, @"(\d+)%");
        return match.Success
            ? Math.Min(100, int.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture))
            : null;
    }

    private static bool SetLinux(int volume)
    {
        if (Run("pactl", "set-sink-volume", "@DEFAULT_SINK@", $"{volume}%") != null)
            return Run("pactl", "set-sink-mute", "@DEFAULT_SINK@", volume == 0 ? "1" : "0") != null;

        return Run("amixer", "sset", "Master", $"{volume}%", volume == 0 ? "mute" : "unmute") != null;
    }

    // null — програми немає або вона завершилася з помилкою
    private static string? Run(string fileName, params string[] arguments)
    {
        try
        {
            var info = new ProcessStartInfo(fileName) { RedirectStandardOutput = true, UseShellExecute = false };
            info.Environment["LC_ALL"] = "C";
            foreach (var argument in arguments)
                info.ArgumentList.Add(argument);

            using var process = Process.Start(info)!;
            var output = process.StandardOutput.ReadToEnd();
            process.WaitForExit();
            return process.ExitCode == 0 ? output : null;
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[Volume] {fileName}: {ex.Message}");
            return null;
        }
    }

    [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDeviceEnumerator
    {
        void EnumAudioEndpoints(int dataFlow, int stateMask, out IntPtr devices);
        void GetDefaultAudioEndpoint(int dataFlow, int role, out IMMDevice device);
    }

    [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDevice
    {
        void Activate(ref Guid id, int context, IntPtr activationParams, [MarshalAs(UnmanagedType.IUnknown)] out object instance);
    }

    // Порядок методів має збігатися з endpointvolume.h
    [ComImport, Guid("5CDF2C82-841E-4546-9722-0CF74078229A"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioEndpointVolume
    {
        void RegisterControlChangeNotify(IntPtr notify);
        void UnregisterControlChangeNotify(IntPtr notify);
        void GetChannelCount(out uint count);
        void SetMasterVolumeLevel(float level, ref Guid context);
        void SetMasterVolumeLevelScalar(float level, ref Guid context);
        void GetMasterVolumeLevel(out float level);
        void GetMasterVolumeLevelScalar(out float level);
        void SetChannelVolumeLevel(uint channel, float level, ref Guid context);
        void SetChannelVolumeLevelScalar(uint channel, float level, ref Guid context);
        void GetChannelVolumeLevel(uint channel, out float level);
        void GetChannelVolumeLevelScalar(uint channel, out float level);
        void SetMute([MarshalAs(UnmanagedType.Bool)] bool mute, ref Guid context);
        void GetMute([MarshalAs(UnmanagedType.Bool)] out bool mute);
    }
}
