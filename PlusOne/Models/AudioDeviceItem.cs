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
    private double _lastAudibleVolume;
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
        _lastAudibleVolume = _volume > 0 ? _volume : 68;
    }

    public string DeviceId { get; }
    public string Name { get; }
    public string ConnectionType { get; }
    public bool IsDefault { get; }
    public string ConnectionSummary => IsDefault ? $"{ConnectionType} • Default" : ConnectionType;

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

    public bool IsEffectivelyMuted => _isMuted || _volume <= 0;

    public double EffectiveVolume
    {
        get => _isMuted ? 0 : _volume;
        set
        {
            _volume = Math.Clamp(value, 0, 100);
            if (_volume > 0)
            {
                _lastAudibleVolume = _volume;
                if (_isMuted)
                {
                    _isMuted = false;
                    OnPropertyChanged(nameof(IsMuted));
                }
            }
            OnPropertyChanged();
            NotifyMuteVisualsChanged();
        }
    }

    public bool IsMuted
    {
        get => _isMuted;
        set
        {
            if (!value && _volume <= 0)
            {
                _volume = _lastAudibleVolume > 0 ? _lastAudibleVolume : 68;
            }
            if (_isMuted == value && (value || _volume > 0)) return;
            _isMuted = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(EffectiveVolume));
            NotifyMuteVisualsChanged();
        }
    }

    public void ToggleMuteSmart()
    {
        if (IsEffectivelyMuted)
        {
            _isMuted = false;
            if (_volume <= 0)
            {
                _volume = _lastAudibleVolume > 0 ? _lastAudibleVolume : 68;
            }
        }
        else
        {
            if (_volume > 0)
            {
                _lastAudibleVolume = _volume;
            }
            _isMuted = true;
        }

        OnPropertyChanged(nameof(IsMuted));
        OnPropertyChanged(nameof(EffectiveVolume));
        NotifyMuteVisualsChanged();
    }

    public Brush MuteButtonBackground => (Brush)Application.Current.FindResource(
        IsEffectivelyMuted ? "PrimaryDarkBrush" : "CardBackgroundBrush");

    public Brush MuteIconBrush => (Brush)Application.Current.FindResource(
        IsEffectivelyMuted ? "TextOnDarkBrush" : "PrimaryDarkBrush");

    public Geometry MuteIconGeometry => (Geometry)Application.Current.FindResource(
        IsEffectivelyMuted ? "VlcVolumeMuteGeometry" : "VlcVolumeHighGeometry");

    public string MuteToolTip => IsEffectivelyMuted ? "Unmute device" : "Mute device";

    public string VolumePercentLabel => IsEffectivelyMuted ? "Muted" : $"{Math.Round(_volume):0}%";

    private void NotifyMuteVisualsChanged()
    {
        OnPropertyChanged(nameof(IsEffectivelyMuted));
        OnPropertyChanged(nameof(MuteButtonBackground));
        OnPropertyChanged(nameof(MuteIconBrush));
        OnPropertyChanged(nameof(MuteIconGeometry));
        OnPropertyChanged(nameof(MuteToolTip));
        OnPropertyChanged(nameof(VolumePercentLabel));
    }

    public int SyncOffsetMs
    {
        get => _syncOffsetMs;
        set
        {
            int clamped = Math.Clamp(value, -1000, 1000);
            if (_syncOffsetMs == clamped) return;
            _syncOffsetMs = clamped;
            OnPropertyChanged();
            OnPropertyChanged(nameof(SyncLabel));
        }
    }

    public string SyncLabel => _syncOffsetMs == 0
        ? "0 ms (Synced)"
        : _syncOffsetMs < 0
            ? $"{_syncOffsetMs} ms (Earlier)"
            : $"+{_syncOffsetMs} ms (Later)";

    public event PropertyChangedEventHandler? PropertyChanged;

    private void OnPropertyChanged([CallerMemberName] string? propertyName = null)
        => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
}
