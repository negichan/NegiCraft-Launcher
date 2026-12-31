using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace NegiCraftLauncher.Core.Instances;

public sealed record ScreenshotInfo(
    string FileName,
    string FilePath,
    long SizeBytes,
    DateTime TakenAt);

/// <summary>
/// Lists and deletes game screenshots stored under <c>&lt;gameDirectory&gt;/screenshots</c>.
/// </summary>
public static class ScreenshotManager
{
    public static string ScreenshotsDirectory(string gameDirectory) =>
        Path.Combine(gameDirectory, "screenshots");

    public static IReadOnlyList<ScreenshotInfo> ListScreenshots(string gameDirectory)
    {
        var dir = ScreenshotsDirectory(gameDirectory);
        if (!Directory.Exists(dir)) return Array.Empty<ScreenshotInfo>();

        var result = new List<ScreenshotInfo>();
        foreach (var file in Directory.EnumerateFiles(dir, "*.png", SearchOption.TopDirectoryOnly))
        {
            try
            {
                var fi = new FileInfo(file);
                result.Add(new ScreenshotInfo(fi.Name, fi.FullName, fi.Length, fi.LastWriteTime));
            }
            catch { }
        }

        return result.OrderByDescending(s => s.TakenAt).ToList();
    }

    public static bool DeleteScreenshot(string filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath)) return false;
        RecycleBin.Delete(filePath);
        return !File.Exists(filePath);
    }
}
