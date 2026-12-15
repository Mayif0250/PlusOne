using System;
using System.Collections.Generic;
using PlusOne.Models;

namespace PlusOne.Services;

/// <summary>
/// Discovers active Windows audio playback endpoints and notifies on hot-plug changes.
/// </summary>
public interface IAudioDeviceService : IDisposable
{
    event EventHandler? DevicesChanged;

    IReadOnlyList<AudioDeviceItem> GetOutputDevices();
    AudioDeviceItem? GetDefaultOutputDevice();
}
