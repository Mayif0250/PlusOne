using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using NAudio.CoreAudioApi;
using PlusOne.Models;

namespace PlusOne.Services;

/// <summary>
/// Discovers active Windows audio playback endpoints via WASAPI and monitors hot-plug events.
/// </summary>
public sealed class AudioDeviceService : IAudioDeviceService, AudioDeviceService.IMMNotificationClientCom
{
    private readonly MMDeviceEnumerator _enumerator;
    private readonly IMMDeviceEnumeratorCom? _comEnumerator;
    private readonly object _syncLock = new();
    private bool _disposed;

    public event EventHandler? DevicesChanged;

    public AudioDeviceService()
    {
        _enumerator = new MMDeviceEnumerator();
        try
        {
            _comEnumerator = (IMMDeviceEnumeratorCom)new MMDeviceEnumeratorComObject();
            _comEnumerator.RegisterEndpointNotificationCallback(this);
        }
        catch
        {
            _comEnumerator = null;
        }
    }

    public IReadOnlyList<AudioDeviceItem> GetOutputDevices()
    {
        lock (_syncLock)
        {
            if (_disposed)
            {
                return Array.Empty<AudioDeviceItem>();
            }

            string defaultId = GetDefaultDeviceIdSafe();
            var devices = new List<AudioDeviceItem>();

            foreach (MMDevice mmDevice in _enumerator.EnumerateAudioEndPoints(DataFlow.Render, DeviceState.Active))
            {
                try
                {
                    bool isDefault = string.Equals(mmDevice.ID, defaultId, StringComparison.OrdinalIgnoreCase);
                    string connectionType = DetectConnectionType(mmDevice);
                    double volume = ReadEndpointVolumeSafe(mmDevice);

                    var item = new AudioDeviceItem(
                        name: mmDevice.FriendlyName,
                        connectionType: connectionType,
                        volume: volume,
                        deviceId: mmDevice.ID,
                        isDefault: isDefault,
                        isConnected: true);

                    devices.Add(item);
                }
                catch
                {
                    // Skip endpoints that become unavailable mid-enumeration.
                }
                finally
                {
                    mmDevice.Dispose();
                }
            }

            return devices
                .OrderByDescending(d => d.ConnectionType == "Bluetooth")
                .ThenByDescending(d => d.IsDefault)
                .ThenBy(d => d.Name, StringComparer.CurrentCultureIgnoreCase)
                .ToList();
        }
    }

    public AudioDeviceItem? GetDefaultOutputDevice()
    {
        lock (_syncLock)
        {
            if (_disposed)
            {
                return null;
            }

            try
            {
                using MMDevice mmDevice = _enumerator.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia);
                return new AudioDeviceItem(
                    name: mmDevice.FriendlyName,
                    connectionType: DetectConnectionType(mmDevice),
                    volume: ReadEndpointVolumeSafe(mmDevice),
                    deviceId: mmDevice.ID,
                    isDefault: true,
                    isConnected: true);
            }
            catch
            {
                return null;
            }
        }
    }

    public static void OpenWindowsBluetoothSettings()
    {
        Process.Start(new ProcessStartInfo("ms-settings:bluetooth")
        {
            UseShellExecute = true
        });
    }

    private string GetDefaultDeviceIdSafe()
    {
        try
        {
            using MMDevice defaultDevice = _enumerator.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia);
            return defaultDevice.ID;
        }
        catch
        {
            return string.Empty;
        }
    }

    private static double ReadEndpointVolumeSafe(MMDevice device)
    {
        try
        {
            return Math.Round(device.AudioEndpointVolume.MasterVolumeLevelScalar * 100.0);
        }
        catch
        {
            return 75;
        }
    }

    private static string DetectConnectionType(MMDevice device)
    {
        string friendly = device.FriendlyName ?? string.Empty;
        string iface = GetPropertySafe(device, PropertyKeys.PKEY_DeviceInterface_FriendlyName);
        string instanceId = GetPropertySafe(device, PropertyKeys.PKEY_Device_InstanceId);
        string combined = $"{friendly} {iface} {instanceId}";

        if (ContainsAny(combined, "BTHENUM", "BTHHFENUM", "Bluetooth", "A2DP", "Hands-Free"))
        {
            return "Bluetooth";
        }

        if (ContainsAny(combined, "USB\\", "USB Audio", "USB"))
        {
            return "USB Audio";
        }

        if (ContainsAny(combined, "HDMI", "DisplayPort", "NVIDIA", "AMD High Definition"))
        {
            return "HDMI / Display";
        }

        if (ContainsAny(friendly, "Headphone", "Headset", "Earphone"))
        {
            return "Wired / Jack";
        }

        if (ContainsAny(friendly, "Speaker"))
        {
            return "Built-in Speaker";
        }

        return "Wired / System";
    }

    private static string GetPropertySafe(MMDevice device, PropertyKey key)
    {
        try
        {
            if (device.Properties.Contains(key))
            {
                return device.Properties[key].Value?.ToString() ?? string.Empty;
            }
        }
        catch
        {
            // Ignore unreadable endpoint properties.
        }

        return string.Empty;
    }

    private static bool ContainsAny(string source, params string[] tokens)
    {
        foreach (string token in tokens)
        {
            if (source.Contains(token, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }
        return false;
    }

    public void OnDeviceStateChanged(string deviceId, uint newState) => RaiseDevicesChanged();
    public void OnDeviceAdded(string pwstrDeviceId) => RaiseDevicesChanged();
    public void OnDeviceRemoved(string deviceId) => RaiseDevicesChanged();

    public void OnDefaultDeviceChanged(DataFlow flow, Role role, string defaultDeviceId)
    {
        if (flow == DataFlow.Render && role == Role.Multimedia)
        {
            RaiseDevicesChanged();
        }
    }

    public void OnPropertyValueChanged(string pwstrDeviceId, PropertyKey key)
    {
        // Ignore noisy property updates; state/add/remove cover endpoint availability.
    }

    private void RaiseDevicesChanged()
    {
        if (!_disposed)
        {
            DevicesChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    public void Dispose()
    {
        lock (_syncLock)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            if (_comEnumerator is not null)
            {
                try
                {
                    _comEnumerator.UnregisterEndpointNotificationCallback(this);
                }
                catch
                {
                    // Ignore COM teardown errors during shutdown.
                }
                Marshal.ReleaseComObject(_comEnumerator);
            }
            _enumerator.Dispose();
        }
    }

    [ComImport]
    [Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")]
    private class MMDeviceEnumeratorComObject
    {
    }

    [ComImport]
    [Guid("A95664D2-9614-4F35-A746-DE8DB63617E6")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IMMDeviceEnumeratorCom
    {
        int EnumAudioEndpoints(DataFlow dataFlow, DeviceState stateMask, out IntPtr ppDevices);
        int GetDefaultAudioEndpoint(DataFlow dataFlow, Role role, out IntPtr ppEndpoint);
        int GetDevice([MarshalAs(UnmanagedType.LPWStr)] string pwstrId, out IntPtr ppDevice);
        int RegisterEndpointNotificationCallback(IMMNotificationClientCom pClient);
        int UnregisterEndpointNotificationCallback(IMMNotificationClientCom pClient);
    }

    [ComImport]
    [Guid("7991EEC9-7E89-4D85-8390-6C703CEC60C0")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IMMNotificationClientCom
    {
        void OnDeviceStateChanged([MarshalAs(UnmanagedType.LPWStr)] string deviceId, uint newState);
        void OnDeviceAdded([MarshalAs(UnmanagedType.LPWStr)] string pwstrDeviceId);
        void OnDeviceRemoved([MarshalAs(UnmanagedType.LPWStr)] string deviceId);
        void OnDefaultDeviceChanged(DataFlow flow, Role role, [MarshalAs(UnmanagedType.LPWStr)] string defaultDeviceId);
        void OnPropertyValueChanged([MarshalAs(UnmanagedType.LPWStr)] string pwstrDeviceId, PropertyKey key);
    }
}
