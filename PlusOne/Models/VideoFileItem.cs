using System;

namespace PlusOne.Models;

/// <summary>
/// Represents a discovered video file inside the user's selected media folder.
/// </summary>
public sealed class VideoFileItem
{
    public VideoFileItem(string fileName, string fullPath, string extension, long fileSizeBytes, DateTime lastModified)
    {
        FileName = fileName;
        FullPath = fullPath;
        Extension = extension.TrimStart('.').ToUpperInvariant();
        FileSizeBytes = fileSizeBytes;
        LastModified = lastModified;
    }

    public string FileName { get; }
    public string FullPath { get; }
    public string Extension { get; }
    public long FileSizeBytes { get; }
    public DateTime LastModified { get; }

    public string FileSizeFormatted => FormatBytes(FileSizeBytes);
    public string MetadataSummary => $"{Extension}  •  {FileSizeFormatted}";

    private static string FormatBytes(long bytes)
    {
        string[] units = ["B", "KB", "MB", "GB", "TB"];
        double value = Math.Max(0, bytes);
        int unitIndex = 0;

        while (value >= 1024 && unitIndex < units.Length - 1)
        {
            value /= 1024;
            unitIndex++;
        }

        return unitIndex == 0 ? $"{value:0} {units[unitIndex]}" : $"{value:0.#} {units[unitIndex]}";
    }
}
