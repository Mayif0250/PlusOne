using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using PlusOne.Models;

namespace PlusOne.Services;

/// <summary>
/// Scans local folders for video files and launches playback via the system's default media player.
/// </summary>
public sealed class MediaLibraryService : IMediaLibraryService
{
    private static readonly HashSet<string> SupportedExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".mp4", ".mkv", ".avi", ".mov", ".webm", ".wmv", ".m4v", ".flv"
    };

    public IReadOnlyList<VideoFileItem> GetVideosInFolder(string folderPath)
    {
        if (string.IsNullOrWhiteSpace(folderPath) || !Directory.Exists(folderPath))
        {
            return Array.Empty<VideoFileItem>();
        }

        var results = new List<VideoFileItem>();

        try
        {
            var dirInfo = new DirectoryInfo(folderPath);
            foreach (FileInfo file in dirInfo.EnumerateFiles())
            {
                if (!SupportedExtensions.Contains(file.Extension))
                {
                    continue;
                }

                results.Add(new VideoFileItem(
                    fileName: Path.GetFileNameWithoutExtension(file.Name),
                    fullPath: file.FullName,
                    extension: file.Extension,
                    fileSizeBytes: file.Length,
                    lastModified: file.LastWriteTime));
            }
        }
        catch
        {
            // Return any entries collected before an access error occurred.
        }

        return results
            .OrderBy(v => v.FileName, StringComparer.CurrentCultureIgnoreCase)
            .ToList();
    }

    public void LaunchVideo(string filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
        {
            throw new FileNotFoundException("Selected video file could not be found.", filePath);
        }

        Process.Start(new ProcessStartInfo(filePath)
        {
            UseShellExecute = true
        });
    }
}
