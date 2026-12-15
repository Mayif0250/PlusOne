using System;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Media;

namespace PlusOne.Models;

/// <summary>
/// Represents an audio playback endpoint managed by PlusOne.
/// </summary>
public sealed class AudioDeviceItem : INotifyPropertyChanged
{
    private double _volume;
    private bool _isMuted;
    private int _syncOffsetMs;
    private bool _isConnected;
    private bool _isPlaying;

    public AudioDeviceItem(
        string name,
        string connectionType,
        double volume = 68,
        string deviceId = "",
        bool isDefault = false,
        bool isConnected = true)
    {
        DeviceId = deviceId;
        Name = name;
        ConnectionType = connectionType;
        IsDefault = isDefault;
        _isConnected = isConnected;
        _volume = Math.Clamp(volume, 0, 100);
    }

    public string DeviceId { get; }
    public string Name { get; }
    public string ConnectionType { get; }
    public bool IsDefault { get; }

    public bool IsConnected
    {
        get => _isConnected;
        set
        {
            if (_isConnected == value) return;
            _isConnected = value;
            OnPropertyChanged();
        }
    }

    public bool IsPlaying
    {
        get => _isPlaying;
        set
        {
            if (_isPlaying == value) return;
            _isPlaying = value;
            OnPropertyChanged();
        }
    }

    /// <summary>
    /// Raw configured volume (0 to 100), independent of mute state.
    /// </summary>
    public double RawVolume => _volume;

    public double EffectiveVolume
    {
        get => _isMuted ? 0 : _volume;
        set
        {
            _volume = Math.Clamp(value, 0, 100);
            if (_volume > 0 && _isMuted)
            {
                _isMuted = false;
                OnPropertyChanged(nameof(IsMuted));
                OnPropertyChanged(nameof(MuteButtonBackground));
                OnPropertyChanged(nameof(MuteIconBrush));
            }
            OnPropertyChanged();
        }
    }

    public bool IsMuted
    {
        get => _isMuted;
        set
        {
            if (_isMuted == value) return;
            _isMuted = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(EffectiveVolume));
            OnPropertyChanged(nameof(MuteButtonBackground));
            OnPropertyChanged(nameof(MuteIconBrush));
        }
    }

    public Brush MuteButtonBackground => (Brush)Application.Current.FindResource(
        _isMuted ? "PrimaryDarkBrush" : "InsetSurfaceBrush");

    public Brush MuteIconBrush => (Brush)Application.Current.FindResource(
        _isMuted ? "TextOnDarkBrush" : "PrimaryDarkBrush");

    public int SyncOffsetMs
    {
        get => _syncOffsetMs;
        set
        {
            int clamped = Math.Clamp(value, -500, 500);
            if (_syncOffsetMs == clamped) return;
            _syncOffsetMs = clamped;
            OnPropertyChanged();
            OnPropertyChanged(nameof(SyncLabel));
        }
    }

    public string SyncLabel => _syncOffsetMs == 0
        ? "Sync Control"
        : $"Sync Control ({(_syncOffsetMs > 0 ? "+" : "")}{_syncOffsetMs} ms)";

    public event PropertyChangedEventHandler? PropertyChanged;

    private void OnPropertyChanged([CallerMemberName] string? propertyName = null)
        => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
}
