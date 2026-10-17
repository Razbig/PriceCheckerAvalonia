using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using LibVLCSharp.Shared;

namespace PriceCheckerAvalonia.Services;

internal static class LibVlcRuntime
{
    private static readonly object Sync = new();
    private static LibVLC? _instance;
    private static Exception? _initializationFailure;

    public static LibVLC GetInstance(Action<string> writeDiagnostic)
    {
        lock (Sync)
        {
            if (_initializationFailure != null)
                throw new InvalidOperationException("LibVLC initialization previously failed.", _initializationFailure);

            if (_instance != null)
                return _instance;

            try
            {
                writeDiagnostic(
                    $"LibVLC initialization started. OS: {RuntimeInformation.OSDescription}; " +
                    $"process architecture: {RuntimeInformation.ProcessArchitecture}; " +
                    $"application directory: {AppContext.BaseDirectory}.");

                var source = "platform default";
                if (OperatingSystem.IsLinux())
                {
                    source = GetLinuxSource(writeDiagnostic);
                    writeDiagnostic("Registering Linux LibVLC resolver for the versioned runtime library libvlc.so.5.");
                    NativeLibrary.SetDllImportResolver(typeof(LibVLC).Assembly, ResolveLinuxLibVlc);
                    LibVLCSharp.Shared.Core.Initialize();
                }
                else if (OperatingSystem.IsWindows())
                {
                    var bundledWindowsDirectory = GetBundledWindowsDirectory(writeDiagnostic);
                    if (bundledWindowsDirectory != null)
                    {
                        LibVLCSharp.Shared.Core.Initialize(bundledWindowsDirectory);
                        source = $"bundled Windows ({bundledWindowsDirectory})";
                    }
                    else
                    {
                        LibVLCSharp.Shared.Core.Initialize();
                    }
                }
                else
                {
                    LibVLCSharp.Shared.Core.Initialize();
                }

                _instance = new LibVLC();
                writeDiagnostic($"LibVLC initialization succeeded. Source: {source}.");
                return _instance;
            }
            catch (Exception ex)
            {
                _initializationFailure = ex;
                writeDiagnostic($"LibVLC initialization failed. {ex}");
                throw;
            }
        }
    }

    private static IntPtr ResolveLinuxLibVlc(
        string libraryName,
        Assembly assembly,
        DllImportSearchPath? searchPath)
    {
        if (!string.Equals(libraryName, "libvlc", StringComparison.Ordinal))
            return IntPtr.Zero;

        return NativeLibrary.Load("libvlc.so.5", assembly, searchPath);
    }

    private static string? GetBundledWindowsDirectory(Action<string> writeDiagnostic)
    {
        var architectureDirectory = RuntimeInformation.ProcessArchitecture switch
        {
            Architecture.X64 => "win-x64",
            Architecture.X86 => "win-x86",
            _ => null
        };

        if (architectureDirectory == null)
        {
            writeDiagnostic($"No bundled Windows VLC architecture mapping for {RuntimeInformation.ProcessArchitecture}; using platform default.");
            return null;
        }

        var candidate = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "libvlc", architectureDirectory));
        var libVlcPath = Path.Combine(candidate, "libvlc.dll");
        var libVlcCorePath = Path.Combine(candidate, "libvlccore.dll");
        var libVlcExists = File.Exists(libVlcPath);
        var libVlcCoreExists = File.Exists(libVlcCorePath);
        var libVlcVersion = libVlcExists ? FileVersionInfo.GetVersionInfo(libVlcPath).FileVersion : "<missing>";
        var libVlcCoreVersion = libVlcCoreExists ? FileVersionInfo.GetVersionInfo(libVlcCorePath).FileVersion : "<missing>";

        writeDiagnostic($"Bundled Windows VLC candidate: {candidate}; " +
                        $"libvlc.dll: {libVlcExists} (version {libVlcVersion}); " +
                        $"libvlccore.dll: {libVlcCoreExists} (version {libVlcCoreVersion}).");

        return libVlcExists && libVlcCoreExists ? candidate : null;
    }

    private static string GetLinuxSource(Action<string> writeDiagnostic)
    {
        var architecture = RuntimeInformation.ProcessArchitecture.ToString().ToLowerInvariant();
        var appDir = Environment.GetEnvironmentVariable("APPDIR");
        var libraryCandidates = new List<string>();
        var pluginCandidates = new List<string>();

        if (!string.IsNullOrWhiteSpace(appDir))
        {
            libraryCandidates.Add(Path.Combine(appDir, "usr", "lib"));
            pluginCandidates.Add(Path.Combine(appDir, "usr", "lib", "vlc", "plugins"));
        }

        libraryCandidates.Add(Path.Combine(AppContext.BaseDirectory, "lib"));
        libraryCandidates.Add(Path.Combine(AppContext.BaseDirectory, "Native", $"linux-{architecture}", "libvlc", "lib"));
        pluginCandidates.Add(Path.Combine(AppContext.BaseDirectory, "vlc", "plugins"));
        pluginCandidates.Add(Path.Combine(AppContext.BaseDirectory, "Native", $"linux-{architecture}", "libvlc", "plugins"));

        var distinctLibraryCandidates = libraryCandidates
            .Select(Path.GetFullPath)
            .Distinct(StringComparer.Ordinal)
            .ToArray();
        var distinctPluginCandidates = pluginCandidates
            .Select(Path.GetFullPath)
            .Distinct(StringComparer.Ordinal)
            .ToArray();
        var libraryPath = Environment.GetEnvironmentVariable("LD_LIBRARY_PATH") ?? string.Empty;
        var pluginPath = Environment.GetEnvironmentVariable("VLC_PLUGIN_PATH") ?? string.Empty;

        writeDiagnostic($"Linux VLC environment. APPDIR: {appDir ?? "<unset>"}; " +
                        $"LD_LIBRARY_PATH: {libraryPath}; VLC_PLUGIN_PATH: {pluginPath}.");

        string? bundledLibraryDirectory = null;
        foreach (var candidate in distinctLibraryCandidates)
        {
            var libVlcExists = File.Exists(Path.Combine(candidate, "libvlc.so.5"));
            var libVlcCoreExists = File.Exists(Path.Combine(candidate, "libvlccore.so.9"));
            var isInLoaderPath = ContainsPath(libraryPath, candidate);
            writeDiagnostic($"Bundled VLC candidate: {candidate}; " +
                            $"libvlc.so.5: {libVlcExists}; libvlccore.so.9: {libVlcCoreExists}; " +
                            $"in LD_LIBRARY_PATH: {isInLoaderPath}.");

            if (bundledLibraryDirectory == null && libVlcExists && libVlcCoreExists && isInLoaderPath)
                bundledLibraryDirectory = candidate;
        }

        var discoveredPluginDirectory = false;
        foreach (var candidate in distinctPluginCandidates)
        {
            var exists = Directory.Exists(candidate);
            writeDiagnostic($"VLC plugin candidate: {candidate}; exists: {exists}.");
            discoveredPluginDirectory |= exists;
        }

        if (bundledLibraryDirectory != null)
        {
            if (!distinctPluginCandidates.Any(path =>
                    Directory.Exists(path) && ContainsPath(pluginPath, path)))
            {
                writeDiagnostic("Bundled VLC libraries are selected, but VLC_PLUGIN_PATH does not contain a discovered plugin directory.");
            }

            return "bundled";
        }

        writeDiagnostic("No complete bundled VLC library pair is configured in LD_LIBRARY_PATH; trying system VLC.");
        if (!discoveredPluginDirectory)
            writeDiagnostic("No bundled VLC plugin directory was found; system VLC plugins will be used.");
        return "system";
    }

    private static bool ContainsPath(string pathList, string candidate)
    {
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        return pathList
            .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)
            .Any(path => string.Equals(
                Path.TrimEndingDirectorySeparator(Path.GetFullPath(path)),
                Path.TrimEndingDirectorySeparator(candidate),
                comparison));
    }
}
