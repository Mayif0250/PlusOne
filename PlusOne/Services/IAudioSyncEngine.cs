using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using PlusOne.Models;

namespace PlusOne.Services;

/// <summary>
/// Captures system loopback audio and routes it concurrently to multiple output devices with per-device sync offsets.
/// </summary>
public interface IAudioSyncEngine : IDisposable
{
    bool IsStreaming { get; }
    string? CaptureDeviceId { get; }
    int BufferLatencyMs { get; set; }

    event EventHandler<bool>? StreamingStateChanged;
    event EventHandler<string>? EngineError;

    Task StartAsync(IEnumerable<AudioDeviceItem> targetDevices, string? captureDeviceId = null);
    Task StopAsync();

    void AddDevice(AudioDeviceItem device);
    void RemoveDevice(string deviceId);
    void UpdateDeviceVolume(string deviceId, double effectiveVolume);
    void UpdateDeviceSyncOffset(string deviceId, int syncOffsetMs);
}
