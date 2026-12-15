using PlusOne.Models;

namespace PlusOne.Services;

/// <summary>
/// Loads and saves PlusOne configuration and per-device sync calibration profiles.
/// </summary>
public interface ISettingsService
{
    AppSettings Load();
    void Save(AppSettings settings);
}
