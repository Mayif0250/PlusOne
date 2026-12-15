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
    bool IsDirectPcmMode { get; }
    string? CaptureDeviceId { get; }
    int BufferLatencyMs { get; set; }

    event EventHandler<bool>? StreamingStateChanged;
    event EventHandler<string>? EngineError;

    Task StartAsync(IEnumerable<AudioDeviceItem> targetDevices, string? captureDeviceId = null);
    Task StartDirectPcmAsync(IEnumerable<AudioDeviceItem> targetDevices, int sampleRate = 48000, int channels = 2, int bitsPerSample = 16);
    Task StopAsync();

    void PushDirectPcmSamples(ReadOnlySpan<byte> pcmBytes);
    void FlushBuffers();

    void AddDevice(AudioDeviceItem device);
    void RemoveDevice(string deviceId);
    void UpdateDeviceVolume(string deviceId, double effectiveVolume);
    void UpdateDeviceSyncOffset(string deviceId, int syncOffsetMs);
}
