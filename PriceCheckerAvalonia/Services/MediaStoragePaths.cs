using System;
using System.IO;

namespace PriceCheckerAvalonia.Services;

internal static class MediaStoragePaths
{
    public static string GetVideoFolder()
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

    public static string GetThumbnailCacheFolder()
    {
        var cacheFolder = Path.Combine(GetVideoFolder(), "thumbnails");
        Directory.CreateDirectory(cacheFolder);
        return cacheFolder;
    }
}
