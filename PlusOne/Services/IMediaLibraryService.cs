using System.Collections.Generic;
using PlusOne.Models;

namespace PlusOne.Services;

/// <summary>
/// Discovers supported video files in a folder and launches them in the user's preferred media player.
/// </summary>
public interface IMediaLibraryService
{
    IReadOnlyList<VideoFileItem> GetVideosInFolder(string folderPath);
    void LaunchVideo(string filePath);
}
