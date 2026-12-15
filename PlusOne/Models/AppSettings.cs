using System.Collections.Generic;

namespace PlusOne.Models;

/// <summary>
/// Persisted application configuration and per-device calibration profiles.
/// </summary>
public sealed class AppSettings
{
    public bool UseBuiltInPlayer { get; set; } = true;
    public string LastVideoFolder { get; set; } = string.Empty;
    public string LoopbackDeviceId { get; set; } = string.Empty;
    public int BufferLatencyMs { get; set; } = 50;
    public int BaseSyncAnchorMs { get; set; } = 250;
    public Dictionary<string, DeviceCalibrationProfile> DeviceProfiles { get; set; } = new();
}

public sealed class DeviceCalibrationProfile
{
    public double Volume { get; set; } = 80;
    public int SyncOffsetMs { get; set; } = 0;
    public bool IsMuted { get; set; }
}
