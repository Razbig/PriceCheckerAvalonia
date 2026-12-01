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
    private static string? _linuxBundledLibraryDirectory;
    private static string? _linuxBundledPluginDirectory;
    private static IntPtr _linuxLibVlcCoreHandle;
    private static Action<string>? _linuxDiagnosticWriter;
    private static bool _linuxBundledLoadFailed;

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
                    _linuxBundledLoadFailed = false;
                    _linuxDiagnosticWriter = writeDiagnostic;
                    source = GetLinuxSource(writeDiagnostic);
                    writeDiagnostic("Registering Linux LibVLC resolver for the versioned runtime library libvlc.so.5.");
                    NativeLibrary.SetDllImportResolver(typeof(LibVLC).Assembly, ResolveLinuxLibVlc);
                    LibVLCSharp.Shared.Core.Initialize();
                    if (_linuxBundledLoadFailed)
                        source = "system fallback after bundled VLC load failure";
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

                _instance = OperatingSystem.IsLinux() && _linuxBundledPluginDirectory != null
                    ? new LibVLC($"--plugin-path={_linuxBundledPluginDirectory}")
                    : new LibVLC();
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

        if (_linuxBundledLibraryDirectory != null)
        {
            var corePath = Path.Combine(_linuxBundledLibraryDirectory, "libvlccore.so.9");
            var libVlcPath = Path.Combine(_linuxBundledLibraryDirectory, "libvlc.so.5");
            try
            {
                if (_linuxLibVlcCoreHandle == IntPtr.Zero)
                    _linuxLibVlcCoreHandle = NativeLibrary.Load(corePath);

                return NativeLibrary.Load(libVlcPath);
            }
            catch (Exception ex) when (ex is DllNotFoundException or BadImageFormatException)
            {
                if (_linuxLibVlcCoreHandle != IntPtr.Zero)
                {
                    NativeLibrary.Free(_linuxLibVlcCoreHandle);
                    _linuxLibVlcCoreHandle = IntPtr.Zero;
                }

                _linuxBundledLibraryDirectory = null;
                _linuxBundledPluginDirectory = null;
                _linuxBundledLoadFailed = true;
                _linuxDiagnosticWriter?.Invoke(
                    $"Bundled VLC could not be loaded; trying the system libvlc.so.5. {ex}");
                return NativeLibrary.Load("libvlc.so.5");
            }
        }

        return NativeLibrary.Load("libvlc.so.5");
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

        _linuxBundledLibraryDirectory = null;
        _linuxBundledPluginDirectory = null;
        foreach (var candidate in distinctLibraryCandidates)
        {
            var libVlcExists = File.Exists(Path.Combine(candidate, "libvlc.so.5"));
            var libVlcCoreExists = File.Exists(Path.Combine(candidate, "libvlccore.so.9"));
            var isInLoaderPath = ContainsPath(libraryPath, candidate);
            writeDiagnostic($"Bundled VLC candidate: {candidate}; " +
                            $"libvlc.so.5: {libVlcExists}; libvlccore.so.9: {libVlcCoreExists}; " +
                            $"in LD_LIBRARY_PATH: {isInLoaderPath}.");

            if (_linuxBundledLibraryDirectory == null && libVlcExists && libVlcCoreExists)
                _linuxBundledLibraryDirectory = candidate;
        }

        var discoveredPluginDirectory = false;
        foreach (var candidate in distinctPluginCandidates)
        {
            var exists = Directory.Exists(candidate);
            writeDiagnostic($"VLC plugin candidate: {candidate}; exists: {exists}.");
            discoveredPluginDirectory |= exists;
            if (_linuxBundledLibraryDirectory != null && _linuxBundledPluginDirectory == null && exists)
                _linuxBundledPluginDirectory = candidate;
        }

        if (_linuxBundledLibraryDirectory != null)
        {
            writeDiagnostic($"Selected bundled VLC libraries: {_linuxBundledLibraryDirectory}; " +
                            $"selected plugin directory: {_linuxBundledPluginDirectory ?? "<not found>"}.");
            if (_linuxBundledPluginDirectory == null &&
                !distinctPluginCandidates.Any(path => Directory.Exists(path) && ContainsPath(pluginPath, path)))
            {
                writeDiagnostic("Bundled VLC libraries are selected, but no bundled plugin directory was found; VLC will use its default plugin search paths.");
            }

            return "bundled";
        }

        writeDiagnostic("No complete bundled VLC library pair was found; trying system VLC.");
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
