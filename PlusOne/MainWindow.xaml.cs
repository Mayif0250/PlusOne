using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using LibVLCSharp.Shared;
using LibVLCSharp.Shared.Structures;
using Microsoft.Win32;
using PlusOne.Models;
using PlusOne.Services;
using VlcMediaPlayer = LibVLCSharp.Shared.MediaPlayer;

namespace PlusOne;

/// <summary>
/// Interaction logic for MainWindow.xaml
/// </summary>
public partial class MainWindow : Window
{
    private const double IslandCollapsedWidth = 256;
    private const double IslandExpandedWidth = 432;
    private const double IslandCollapsedHeight = 38;
    private const double IslandExpandedHeight = 46;

    private readonly TextBlock[] _deviceNameLabels;
    private readonly AudioDeviceItem?[] _pairedSlots = new AudioDeviceItem?[4];
    private readonly ObservableCollection<AudioDeviceItem> _managedDevices = [];
    private readonly DispatcherTimer _islandCollapseTimer;
    private readonly IAudioDeviceService _audioDeviceService;
    private readonly IAudioSyncEngine _audioSyncEngine;
    private readonly IMediaLibraryService _mediaLibraryService;
    private readonly ISettingsService _settingsService;
    private readonly SyncPulseService _syncPulseService;
    private readonly object _vlcPcmLock = new();
    private AppSettings _appSettings;
    private IReadOnlyList<AudioDeviceItem> _availableDevices = [];
    private string _selectedFolderPath = string.Empty;
    private UniformGrid? _deviceCardsUniformGrid;
    private bool _isIslandExpanded;
    private bool _isTogglingStream;
    private bool _isLoadingSettingsUi;
    private bool _isSyncingNavState;
    private string _lastMainTab = "Home";
    private ContextMenu? _activeContextMenu;
    private FrameworkElement? _suppressReopenOwner;
    private long _suppressReopenTick;
    private readonly HashSet<FrameworkElement> _hookedDropdownOwners = [];

    private LibVLC? _libVlc;
    private VlcMediaPlayer? _mediaPlayer;
    private VlcMediaPlayer.LibVLCAudioPlayCb? _vlcAudioPlayCb;
    private VlcMediaPlayer.LibVLCAudioPauseCb? _vlcAudioPauseCb;
    private VlcMediaPlayer.LibVLCAudioResumeCb? _vlcAudioResumeCb;
    private VlcMediaPlayer.LibVLCAudioFlushCb? _vlcAudioFlushCb;
    private VlcMediaPlayer.LibVLCAudioDrainCb? _vlcAudioDrainCb;
    private byte[] _vlcAudioScratch = Array.Empty<byte>();
    private bool _isSeekingSlider;
    private bool _isTheaterMode;
    private bool _isFullscreen;
    private bool _isFullscreenHudVisible;
    private bool _hasLastFullscreenMousePos;
    private Point _lastFullscreenMousePos;
    private WindowState _preFullscreenWindowState = WindowState.Normal;
    private readonly DispatcherTimer _fullscreenHudTimer;

    private IReadOnlyList<VideoFileItem> _allFolderVideos = Array.Empty<VideoFileItem>();
    private VideoFileItem? _currentVideo;
    private bool _isLoopEnabled;
    private bool _showRemainingTime;
    private bool _isSyncingMasterVolume;
    private long _lastMediaLengthMs;
    private long _lastMediaTimeMs;

    public MainWindow()
    {
        InitializeComponent();
        ApplyScreenSizing();
        _deviceNameLabels = [DeviceName0, DeviceName1, DeviceName2, DeviceName3];
        DeviceCardsItemsControl.ItemsSource = _managedDevices;
        HudDeviceItemsControl.ItemsSource = _managedDevices;

        _settingsService = new SettingsService();
        _appSettings = _settingsService.Load();

        _audioDeviceService = new AudioDeviceService();
        _audioSyncEngine = new AudioSyncEngine
        {
            BufferLatencyMs = Math.Clamp(_appSettings.BufferLatencyMs, 25, 200)
        };
        _mediaLibraryService = new MediaLibraryService();
        _syncPulseService = new SyncPulseService();

        _audioDeviceService.DevicesChanged += AudioDeviceService_DevicesChanged;
        _audioSyncEngine.StreamingStateChanged += AudioSyncEngine_StreamingStateChanged;
        _audioSyncEngine.EngineError += AudioSyncEngine_EngineError;
        _syncPulseService.PlayingStateChanged += SyncPulseService_PlayingStateChanged;

        InitializePlayerModeToggle();
        RefreshAudioDevices(autoPopulateManaged: true);

        if (!string.IsNullOrWhiteSpace(_appSettings.LastVideoFolder) && Directory.Exists(_appSettings.LastVideoFolder))
        {
            LoadVideoFolder(_appSettings.LastVideoFolder, saveToSettings: false);
        }

        _islandCollapseTimer = new DispatcherTimer
        {
            Interval = TimeSpan.FromMilliseconds(260)
        };
        _islandCollapseTimer.Tick += (_, _) =>
        {
            _islandCollapseTimer.Stop();
            SetIslandExpanded(false);
        };

        _fullscreenHudTimer = new DispatcherTimer
        {
            Interval = TimeSpan.FromSeconds(2.5)
        };
        _fullscreenHudTimer.Tick += FullscreenHudTimer_Tick;

        Loaded += (_, _) =>
        {
            InitializeVlcPlayer();
            AnimatePageEntrance(HomeViewGrid, HomeViewTransform);
        };
        Closed += (_, _) =>
        {
            _audioDeviceService.DevicesChanged -= AudioDeviceService_DevicesChanged;
            _audioSyncEngine.StreamingStateChanged -= AudioSyncEngine_StreamingStateChanged;
            _audioSyncEngine.EngineError -= AudioSyncEngine_EngineError;
            _syncPulseService.PlayingStateChanged -= SyncPulseService_PlayingStateChanged;

            _settingsService.Save(_appSettings);

            foreach (AudioDeviceItem device in _managedDevices)
            {
                device.PropertyChanged -= ManagedDevice_PropertyChanged;
            }

            DisposeVlcPlayer();
            _syncPulseService.Dispose();
            _audioSyncEngine.Dispose();
            _audioDeviceService.Dispose();
        };
    }

    private void ApplyScreenSizing()
    {
        Rect workArea = SystemParameters.WorkArea;

        Width = Math.Round(workArea.Width * 0.84);
        Height = Math.Round(workArea.Height * 0.90);

        MinWidth = Math.Min(760, Math.Round(workArea.Width * 0.70));
        MinHeight = Math.Min(560, Math.Round(workArea.Height * 0.72));

        Left = workArea.Left + Math.Round((workArea.Width - Width) / 2);
        Top = workArea.Top + Math.Round((workArea.Height - Height) / 2);
    }

    private void DynamicIsland_MouseEnter(object sender, MouseEventArgs e)
    {
        _islandCollapseTimer.Stop();
        SetIslandExpanded(true);
    }

    private void DynamicIsland_MouseLeave(object sender, MouseEventArgs e)
    {
        _islandCollapseTimer.Stop();
        _islandCollapseTimer.Start();
    }

    private void DynamicIsland_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (!_isIslandExpanded)
        {
            _islandCollapseTimer.Stop();
            SetIslandExpanded(true);
        }
    }

    private void DynamicIslandBorder_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (e.NewSize.Width <= 0 || e.NewSize.Height <= 0)
        {
            return;
        }

        double outerRadius = e.NewSize.Height / 2.0;
        DynamicIslandBorder.CornerRadius = new CornerRadius(outerRadius);

        double innerWidth = Math.Max(0, e.NewSize.Width - 2);
        double innerHeight = Math.Max(0, e.NewSize.Height - 2);
        double innerRadius = Math.Max(0, outerRadius - 1);
        IslandClipContainer.Clip = new RectangleGeometry(
            new Rect(0, 0, innerWidth, innerHeight),
            innerRadius,
            innerRadius);
    }

    private void SetIslandExpanded(bool expanded)
    {
        if (_isIslandExpanded == expanded)
        {
            return;
        }

        _isIslandExpanded = expanded;

        double targetWidth = expanded ? IslandExpandedWidth : IslandCollapsedWidth;
        double targetHeight = expanded ? IslandExpandedHeight : IslandCollapsedHeight;

        var widthAnim = new DoubleAnimationUsingKeyFrames();
        var heightAnim = new DoubleAnimationUsingKeyFrames();

        if (expanded)
        {
            // Calm, silky Apple Dynamic Island spring bloom
            widthAnim.KeyFrames.Add(new SplineDoubleKeyFrame(
                targetWidth + 8,
                KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(310)),
                new KeySpline(0.16, 1.0, 0.30, 1.0)));
            widthAnim.KeyFrames.Add(new SplineDoubleKeyFrame(
                targetWidth,
                KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(580)),
                new KeySpline(0.28, 0.0, 0.22, 1.0)));

            heightAnim.KeyFrames.Add(new SplineDoubleKeyFrame(
                targetHeight + 2,
                KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(310)),
                new KeySpline(0.16, 1.0, 0.30, 1.0)));
            heightAnim.KeyFrames.Add(new SplineDoubleKeyFrame(
                targetHeight,
                KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(580)),
                new KeySpline(0.28, 0.0, 0.22, 1.0)));

            PulseIslandShell(1.022, 1.018, 290, 560);
        }
        else
        {
            // Calm unhurried tuck back to resting capsule
            widthAnim.KeyFrames.Add(new SplineDoubleKeyFrame(
                targetWidth,
                KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(480)),
                new KeySpline(0.20, 1.0, 0.32, 1.0)));

            heightAnim.KeyFrames.Add(new SplineDoubleKeyFrame(
                targetHeight,
                KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(480)),
                new KeySpline(0.20, 1.0, 0.32, 1.0)));

            PulseIslandShell(0.985, 0.985, 210, 450);
        }

        DynamicIslandBorder.BeginAnimation(WidthProperty, widthAnim);
        DynamicIslandBorder.BeginAnimation(HeightProperty, heightAnim);

        UIElement incoming = expanded ? IslandExpandedView : IslandCompactView;
        UIElement outgoing = expanded ? IslandCompactView : IslandExpandedView;
        ScaleTransform incomingScale = expanded ? IslandExpandedScaleTransform : IslandCompactScaleTransform;
        ScaleTransform outgoingScale = expanded ? IslandCompactScaleTransform : IslandExpandedScaleTransform;

        var contentEase = new QuinticEase { EasingMode = EasingMode.EaseOut };

        var fadeOut = new DoubleAnimation(outgoing.Opacity, 0, TimeSpan.FromMilliseconds(expanded ? 220 : 190))
        {
            EasingFunction = contentEase
        };
        fadeOut.Completed += (_, _) =>
        {
            if (_isIslandExpanded == expanded)
            {
                outgoing.Visibility = Visibility.Collapsed;
            }
        };
        outgoing.BeginAnimation(OpacityProperty, fadeOut);
        outgoingScale.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(0.92, TimeSpan.FromMilliseconds(220)) { EasingFunction = contentEase });
        outgoingScale.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(0.92, TimeSpan.FromMilliseconds(220)) { EasingFunction = contentEase });

        incoming.Visibility = Visibility.Visible;
        incoming.IsHitTestVisible = true;
        incoming.BeginAnimation(OpacityProperty, null);
        incomingScale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
        incomingScale.BeginAnimation(ScaleTransform.ScaleYProperty, null);
        incoming.Opacity = 0;
        incomingScale.ScaleX = 0.92;
        incomingScale.ScaleY = 0.92;

        var fadeIn = new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(expanded ? 340 : 320))
        {
            BeginTime = TimeSpan.FromMilliseconds(expanded ? 80 : 70),
            EasingFunction = contentEase
        };
        var scaleInX = new DoubleAnimation(0.92, 1, TimeSpan.FromMilliseconds(expanded ? 420 : 380))
        {
            BeginTime = TimeSpan.FromMilliseconds(expanded ? 50 : 40),
            EasingFunction = contentEase
        };
        var scaleInY = new DoubleAnimation(0.92, 1, TimeSpan.FromMilliseconds(expanded ? 420 : 380))
        {
            BeginTime = TimeSpan.FromMilliseconds(expanded ? 50 : 40),
            EasingFunction = contentEase
        };

        incoming.BeginAnimation(OpacityProperty, fadeIn);
        incomingScale.BeginAnimation(ScaleTransform.ScaleXProperty, scaleInX);
        incomingScale.BeginAnimation(ScaleTransform.ScaleYProperty, scaleInY);
    }

    private void PulseIslandShell(double peakX, double peakY, int peakMs, int settleMs)
    {
        if (IslandShellScaleTransform is null)
        {
            return;
        }

        var scaleXAnim = new DoubleAnimationUsingKeyFrames();
        scaleXAnim.KeyFrames.Add(new SplineDoubleKeyFrame(peakX, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(peakMs)), new KeySpline(0.22, 1.0, 0.36, 1.0)));
        scaleXAnim.KeyFrames.Add(new SplineDoubleKeyFrame(1.0, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(settleMs)), new KeySpline(0.28, 0.0, 0.25, 1.0)));

        var scaleYAnim = new DoubleAnimationUsingKeyFrames();
        scaleYAnim.KeyFrames.Add(new SplineDoubleKeyFrame(peakY, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(peakMs)), new KeySpline(0.22, 1.0, 0.36, 1.0)));
        scaleYAnim.KeyFrames.Add(new SplineDoubleKeyFrame(1.0, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(settleMs)), new KeySpline(0.28, 0.0, 0.25, 1.0)));

        IslandShellScaleTransform.BeginAnimation(ScaleTransform.ScaleXProperty, scaleXAnim);
        IslandShellScaleTransform.BeginAnimation(ScaleTransform.ScaleYProperty, scaleYAnim);
    }

    private void PulseDynamicIslandNotice()
    {
        if (!IsLoaded || _isIslandExpanded)
        {
            return;
        }

        PulseIslandShell(1.045, 1.03, 130, 320);
    }

    private void SetIslandLiveWaveform(bool active)
    {
        if (IslandLiveWaveform is null || IslandStatusDot is null)
        {
            return;
        }

        if (active)
        {
            IslandStatusDot.Visibility = Visibility.Collapsed;
            IslandLiveWaveform.Visibility = Visibility.Visible;

            StartWaveformBarAnimation(WaveBar1Scale, 0.35, 1.0, 460, 0);
            StartWaveformBarAnimation(WaveBar2Scale, 0.95, 0.28, 380, 110);
            StartWaveformBarAnimation(WaveBar3Scale, 0.42, 0.92, 520, 200);
        }
        else
        {
            WaveBar1Scale.BeginAnimation(ScaleTransform.ScaleYProperty, null);
            WaveBar2Scale.BeginAnimation(ScaleTransform.ScaleYProperty, null);
            WaveBar3Scale.BeginAnimation(ScaleTransform.ScaleYProperty, null);
            IslandLiveWaveform.Visibility = Visibility.Collapsed;
            IslandStatusDot.Visibility = Visibility.Visible;
        }
    }

    private static void StartWaveformBarAnimation(ScaleTransform target, double from, double to, int durationMs, int delayMs)
    {
        var anim = new DoubleAnimation(from, to, TimeSpan.FromMilliseconds(durationMs))
        {
            BeginTime = TimeSpan.FromMilliseconds(delayMs),
            AutoReverse = true,
            RepeatBehavior = RepeatBehavior.Forever,
            EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut }
        };
        target.BeginAnimation(ScaleTransform.ScaleYProperty, anim);
    }

    private void NavTab_Checked(object sender, RoutedEventArgs e)
    {
        if (_isSyncingNavState || IslandActiveLabel is null || IslandActiveIcon is null ||
            sender is not RadioButton { Tag: string tabName })
        {
            return;
        }

        _lastMainTab = tabName;
        IslandActiveLabel.Text = tabName;

        string geometryKey = tabName switch
        {
            "Device Manager" => "GearIconGeometry",
            "Contact Us" => "ContactIconGeometry",
            _ => "HomeIconGeometry"
        };

        IslandActiveIcon.Data = (Geometry)FindResource(geometryKey);
        SettingsButton?.ClearValue(BackgroundProperty);
        SettingsButton?.ClearValue(BorderBrushProperty);

        if (HomeViewGrid is null || DeviceManagerViewBorder is null || ContactUsViewBorder is null || SettingsViewBorder is null)
        {
            return;
        }

        ShowActiveTabPage(tabName);
    }

    private void SetVideoStageRenderActive(bool active)
    {
        if (PlayerVideoView is null || VideoViewOverlayGrid is null)
        {
            return;
        }

        PlayerVideoView.Visibility = active ? Visibility.Visible : Visibility.Collapsed;
        VideoViewOverlayGrid.Visibility = active ? Visibility.Visible : Visibility.Collapsed;
        VideoViewOverlayGrid.IsHitTestVisible = active;
    }

    private bool IsVideoPlayerStageActive() =>
        HomeViewGrid.Visibility == Visibility.Visible &&
        InlinePlayerPanel.Visibility == Visibility.Visible &&
        SettingsViewBorder.Visibility != Visibility.Visible &&
        _currentVideo is not null;

    private void ShowActiveTabPage(string tabName)
    {
        if (_isFullscreen)
        {
            SetFullscreen(false);
        }

        if (InlinePlayerPanel.Visibility == Visibility.Visible && _mediaPlayer?.IsPlaying == true)
        {
            _mediaPlayer.Pause();
        }

        SettingsViewBorder.Visibility = Visibility.Collapsed;

        switch (tabName)
        {
            case "Device Manager":
                SetVideoStageRenderActive(false);
                HomeViewGrid.Visibility = Visibility.Collapsed;
                ContactUsViewBorder.Visibility = Visibility.Collapsed;
                if (DeviceManagerViewBorder.Visibility != Visibility.Visible)
                {
                    DeviceManagerViewBorder.Visibility = Visibility.Visible;
                    AnimatePageEntrance(DeviceManagerViewBorder, DeviceManagerTransform);
                }
                break;

            case "Contact Us":
                SetVideoStageRenderActive(false);
                HomeViewGrid.Visibility = Visibility.Collapsed;
                DeviceManagerViewBorder.Visibility = Visibility.Collapsed;
                if (ContactUsViewBorder.Visibility != Visibility.Visible)
                {
                    ContactUsViewBorder.Visibility = Visibility.Visible;
                    AnimatePageEntrance(ContactUsViewBorder, ContactUsTransform);
                }
                break;

            default:
                DeviceManagerViewBorder.Visibility = Visibility.Collapsed;
                ContactUsViewBorder.Visibility = Visibility.Collapsed;
                if (HomeViewGrid.Visibility != Visibility.Visible)
                {
                    HomeViewGrid.Visibility = Visibility.Visible;
                    AnimatePageEntrance(HomeViewGrid, HomeViewTransform);
                }
                SetVideoStageRenderActive(InlinePlayerPanel.Visibility == Visibility.Visible && _currentVideo is not null);
                break;
        }
    }

    private static void AnimatePageEntrance(UIElement page, TranslateTransform transform)
    {
        var duration = TimeSpan.FromMilliseconds(320);
        var ease = new QuinticEase { EasingMode = EasingMode.EaseOut };

        page.BeginAnimation(OpacityProperty, null);
        page.Opacity = 0;

        transform.BeginAnimation(TranslateTransform.YProperty, null);
        transform.Y = 12;

        page.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, duration)
        {
            EasingFunction = ease
        });
        transform.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(12, 0, duration)
        {
            EasingFunction = ease
        });
    }

    private static void AnimateElementFadeOut(UIElement element, Action? onCompleted = null)
    {
        if (element.Visibility != Visibility.Visible)
        {
            onCompleted?.Invoke();
            return;
        }

        var anim = new DoubleAnimation(element.Opacity, 0, TimeSpan.FromMilliseconds(160))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
        };
        anim.Completed += (_, _) =>
        {
            element.Visibility = Visibility.Collapsed;
            element.BeginAnimation(OpacityProperty, null);
            element.Opacity = 1;
            onCompleted?.Invoke();
        };
        element.BeginAnimation(OpacityProperty, anim);
    }

    private void DeviceCardsUniformGrid_Loaded(object sender, RoutedEventArgs e)
    {
        if (sender is UniformGrid grid)
        {
            _deviceCardsUniformGrid = grid;
            UpdateDeviceCardsColumns(DeviceManagerViewBorder.ActualWidth);
        }
    }

    private void DeviceManagerViewBorder_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        UpdateDeviceCardsColumns(e.NewSize.Width);

        if (DeviceManagerWaveLayer is null)
        {
            return;
        }

        double width = Math.Max(0, e.NewSize.Width - 2);
        double height = Math.Max(0, e.NewSize.Height - 2);
        DeviceManagerWaveLayer.Clip = new RectangleGeometry(new Rect(0, 0, width, height), 21, 21);
    }

    private void UpdateDeviceCardsColumns(double containerWidth)
    {
        if (_deviceCardsUniformGrid is null || containerWidth <= 0)
        {
            return;
        }

        int columns = containerWidth switch
        {
            < 720 => 1,
            < 1120 => 2,
            _ => 3
        };

        if (_deviceCardsUniformGrid.Columns != columns)
        {
            _deviceCardsUniformGrid.Columns = columns;
        }
    }

    private void AudioDeviceService_DevicesChanged(object? sender, EventArgs e)
    {
        Dispatcher.BeginInvoke(() => RefreshAudioDevices(autoPopulateManaged: false));
    }

    private void AudioSyncEngine_StreamingStateChanged(object? sender, bool isStreaming)
    {
        Dispatcher.BeginInvoke(() => UpdateSharingVisualState(isStreaming));
    }

    private void AudioSyncEngine_EngineError(object? sender, string message)
    {
        Dispatcher.BeginInvoke(() =>
            MessageBox.Show(this, message, "PlusOne Audio Engine", MessageBoxButton.OK, MessageBoxImage.Warning));
    }

    private void ManagedDevice_PropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (sender is not AudioDeviceItem device)
        {
            return;
        }

        if (!string.IsNullOrWhiteSpace(device.DeviceId) &&
            e.PropertyName is nameof(AudioDeviceItem.EffectiveVolume) or nameof(AudioDeviceItem.IsMuted) or nameof(AudioDeviceItem.SyncOffsetMs))
        {
            _appSettings.DeviceProfiles[device.DeviceId] = new DeviceCalibrationProfile
            {
                Volume = device.RawVolume,
                SyncOffsetMs = device.SyncOffsetMs,
                IsMuted = device.IsMuted
            };
        }

        if (!_audioSyncEngine.IsStreaming)
        {
            return;
        }

        if (e.PropertyName is nameof(AudioDeviceItem.EffectiveVolume) or nameof(AudioDeviceItem.IsMuted))
        {
            _audioSyncEngine.UpdateDeviceVolume(device.DeviceId, device.EffectiveVolume);
        }
        else if (e.PropertyName == nameof(AudioDeviceItem.SyncOffsetMs))
        {
            _audioSyncEngine.UpdateDeviceSyncOffset(device.DeviceId, device.SyncOffsetMs);
        }
    }

    private void AddManagedDevice(AudioDeviceItem device)
    {
        if (!string.IsNullOrWhiteSpace(device.DeviceId) &&
            _appSettings.DeviceProfiles.TryGetValue(device.DeviceId, out DeviceCalibrationProfile? saved))
        {
            device.EffectiveVolume = saved.Volume;
            device.SyncOffsetMs = saved.SyncOffsetMs;
            device.IsMuted = saved.IsMuted;
        }

        device.PropertyChanged -= ManagedDevice_PropertyChanged;
        device.PropertyChanged += ManagedDevice_PropertyChanged;
        _managedDevices.Add(device);
    }

    private void RemoveManagedDeviceAt(int index)
    {
        AudioDeviceItem device = _managedDevices[index];
        device.PropertyChanged -= ManagedDevice_PropertyChanged;
        _managedDevices.RemoveAt(index);
        if (_audioSyncEngine.IsStreaming)
        {
            _audioSyncEngine.RemoveDevice(device.DeviceId);
        }
    }

    private void RefreshAudioDevices(bool autoPopulateManaged)
    {
        _availableDevices = _audioDeviceService.GetOutputDevices();
        var availableById = _availableDevices.ToDictionary(d => d.DeviceId, StringComparer.OrdinalIgnoreCase);

        if (autoPopulateManaged)
        {
            for (int i = _managedDevices.Count - 1; i >= 0; i--)
            {
                RemoveManagedDeviceAt(i);
            }

            foreach (AudioDeviceItem device in _availableDevices)
            {
                AddManagedDevice(device);
            }

            // Pre-fill up to 2 slots if real devices are already active on startup.
            int autoSlotCount = Math.Min(2, _availableDevices.Count);
            for (int i = 0; i < autoSlotCount; i++)
            {
                AssignDeviceToSlot(i, _availableDevices[i]);
            }
        }
        else
        {
            // Remove disconnected devices from managed list & home slots, and append newly connected ones.
            for (int i = _managedDevices.Count - 1; i >= 0; i--)
            {
                if (!availableById.ContainsKey(_managedDevices[i].DeviceId))
                {
                    RemoveManagedDeviceAt(i);
                }
            }

            foreach (AudioDeviceItem device in _availableDevices)
            {
                if (!_managedDevices.Any(m => string.Equals(m.DeviceId, device.DeviceId, StringComparison.OrdinalIgnoreCase)))
                {
                    AddManagedDevice(device);
                }
            }

            for (int i = 0; i < _pairedSlots.Length; i++)
            {
                AudioDeviceItem? slotDevice = _pairedSlots[i];
                if (slotDevice is not null && !availableById.ContainsKey(slotDevice.DeviceId))
                {
                    ClearSlot(i);
                }
            }
        }

        UpdateIslandStatus();
    }

    private void AssignDeviceToSlot(int slotIndex, AudioDeviceItem device)
    {
        // Ensure the same device isn't duplicated across two Home slots.
        for (int i = 0; i < _pairedSlots.Length; i++)
        {
            if (i != slotIndex && _pairedSlots[i] is { } existing &&
                string.Equals(existing.DeviceId, device.DeviceId, StringComparison.OrdinalIgnoreCase))
            {
                ClearSlot(i);
            }
        }

        AudioDeviceItem managedInstance = EnsureManagedDevice(device);
        _pairedSlots[slotIndex] = managedInstance;

        TextBlock label = _deviceNameLabels[slotIndex];
        label.Text = managedInstance.Name;
        label.Foreground = (Brush)FindResource("TextPrimaryBrush");
        label.FontWeight = FontWeights.SemiBold;

        if (_audioSyncEngine.IsStreaming)
        {
            _audioSyncEngine.AddDevice(managedInstance);
        }
    }

    private void ClearSlot(int slotIndex)
    {
        AudioDeviceItem? previous = _pairedSlots[slotIndex];
        _pairedSlots[slotIndex] = null;
        TextBlock label = _deviceNameLabels[slotIndex];
        label.Text = "Name";
        label.Foreground = (Brush)FindResource("TextSlotMutedBrush");
        label.FontWeight = FontWeights.Normal;

        if (previous is not null && _audioSyncEngine.IsStreaming)
        {
            _audioSyncEngine.RemoveDevice(previous.DeviceId);
        }
    }

    private AudioDeviceItem EnsureManagedDevice(AudioDeviceItem device)
    {
        AudioDeviceItem? existing = _managedDevices.FirstOrDefault(
            m => string.Equals(m.DeviceId, device.DeviceId, StringComparison.OrdinalIgnoreCase));

        if (existing is not null)
        {
            return existing;
        }

        AddManagedDevice(device);
        return device;
    }

    private void UpdateIslandStatus()
    {
        int connectedCount = _pairedSlots.Count(slot => slot is not null);
        IslandStatusText.Text = _audioSyncEngine.IsStreaming
            ? $"{connectedCount} paired • Live"
            : $"{connectedCount} paired";
        PulseDynamicIslandNotice();
    }

    private void UpdateSharingVisualState(bool isStreaming)
    {
        string labelText = isStreaming ? "Stop Sharing" : "Start Sharing";
        Geometry iconGeometry = Geometry.Parse(isStreaming ? "M6,6 H18 V18 H6 Z" : "M8,5 V19 L19,12 Z");
        Brush buttonBackground = isStreaming
            ? new SolidColorBrush(Color.FromRgb(0x05, 0x96, 0x69))
            : (Brush)FindResource("PrimaryDarkBrush");

        ShareAudioLabel.Text = labelText;
        ShareAudioIcon.Data = iconGeometry;
        ShareAudioButton.Background = buttonBackground;

        DeviceManagerShareLabel.Text = labelText;
        DeviceManagerShareIcon.Data = iconGeometry;
        DeviceManagerShareButton.Background = buttonBackground;

        IslandStatusDot.Fill = isStreaming
            ? new SolidColorBrush(Color.FromRgb(0x10, 0xB9, 0x81))
            : (Brush)FindResource("CardBackgroundBrush");

        SetIslandLiveWaveform(isStreaming);
        UpdateIslandStatus();
    }

    private void BrowseButton_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog
        {
            Title = "Select Video Folder",
            Multiselect = false
        };

        if (dialog.ShowDialog(this) == true && !string.IsNullOrWhiteSpace(dialog.FolderName))
        {
            LoadVideoFolder(dialog.FolderName, saveToSettings: true);
        }
    }

    private void RescanFolderButton_Click(object sender, RoutedEventArgs e)
    {
        if (!string.IsNullOrWhiteSpace(_selectedFolderPath))
        {
            LoadVideoFolder(_selectedFolderPath, saveToSettings: false);
        }
    }

    private void OpenFileButton_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Title = "Open Video File",
            Filter = "Video Files|*.mp4;*.mkv;*.avi;*.mov;*.webm;*.wmv;*.m4v;*.flv|All Files|*.*",
            Multiselect = false
        };

        if (dialog.ShowDialog(this) == true && !string.IsNullOrWhiteSpace(dialog.FileName))
        {
            _ = OpenVideoFilePathAsync(dialog.FileName);
        }
    }

    private void HomeTopCard_DragOver(object sender, DragEventArgs e)
    {
        if (e.Data.GetDataPresent(DataFormats.FileDrop) &&
            e.Data.GetData(DataFormats.FileDrop) is string[] paths &&
            paths.Length > 0 &&
            (Directory.Exists(paths[0]) || IsSupportedVideoFile(paths[0])))
        {
            e.Effects = DragDropEffects.Copy;
        }
        else
        {
            e.Effects = DragDropEffects.None;
        }
        e.Handled = true;
    }

    private void HomeTopCard_Drop(object sender, DragEventArgs e)
    {
        if (!e.Data.GetDataPresent(DataFormats.FileDrop) ||
            e.Data.GetData(DataFormats.FileDrop) is not string[] paths ||
            paths.Length == 0)
        {
            return;
        }

        string dropped = paths[0];
        if (Directory.Exists(dropped))
        {
            LoadVideoFolder(dropped, saveToSettings: true);
        }
        else if (IsSupportedVideoFile(dropped))
        {
            _ = OpenVideoFilePathAsync(dropped);
        }
    }

    private static bool IsSupportedVideoFile(string path)
    {
        if (!File.Exists(path))
        {
            return false;
        }

        string ext = Path.GetExtension(path);
        return ext.Equals(".mp4", StringComparison.OrdinalIgnoreCase) ||
               ext.Equals(".mkv", StringComparison.OrdinalIgnoreCase) ||
               ext.Equals(".avi", StringComparison.OrdinalIgnoreCase) ||
               ext.Equals(".mov", StringComparison.OrdinalIgnoreCase) ||
               ext.Equals(".webm", StringComparison.OrdinalIgnoreCase) ||
               ext.Equals(".wmv", StringComparison.OrdinalIgnoreCase) ||
               ext.Equals(".m4v", StringComparison.OrdinalIgnoreCase) ||
               ext.Equals(".flv", StringComparison.OrdinalIgnoreCase);
    }

    private async Task OpenVideoFilePathAsync(string filePath)
    {
        if (!File.Exists(filePath))
        {
            return;
        }

        string? parentDir = Path.GetDirectoryName(filePath);
        if (!string.IsNullOrWhiteSpace(parentDir) && Directory.Exists(parentDir))
        {
            LoadVideoFolder(parentDir, saveToSettings: true);
        }

        VideoFileItem? match = _allFolderVideos.FirstOrDefault(v =>
            string.Equals(v.FullPath, filePath, StringComparison.OrdinalIgnoreCase));

        if (match is null)
        {
            var info = new FileInfo(filePath);
            match = new VideoFileItem(
                Path.GetFileNameWithoutExtension(info.Name),
                info.FullName,
                info.Extension,
                info.Length,
                info.LastWriteTime);
        }

        await PlayVideoInPreferredModeAsync(match);
    }

    private void LoadVideoFolder(string folderPath, bool saveToSettings)
    {
        _selectedFolderPath = folderPath;
        SelectedFolderText.Text = folderPath;
        SelectedFolderText.Foreground = (Brush)FindResource("TextPrimaryBrush");

        if (saveToSettings)
        {
            _appSettings.LastVideoFolder = folderPath;
            _settingsService.Save(_appSettings);
        }

        _allFolderVideos = _mediaLibraryService.GetVideosInFolder(folderPath);
        ApplyVideoLibraryFilter();

        if (_allFolderVideos.Count > 0)
        {
            EmptyFolderPrompt.Visibility = Visibility.Collapsed;
            if (InlinePlayerPanel.Visibility != Visibility.Visible)
            {
                VideoLibraryPanel.Visibility = Visibility.Visible;
                FolderPathBarGrid.Visibility = Visibility.Visible;
            }
        }
        else
        {
            VideoLibraryPanel.Visibility = Visibility.Collapsed;
            if (InlinePlayerPanel.Visibility != Visibility.Visible)
            {
                EmptyFolderPrompt.Visibility = Visibility.Visible;
                FolderPathBarGrid.Visibility = Visibility.Visible;
            }
            FolderPromptTitle.Text = "No Videos Found";
            FolderPromptSubtitle.Text = "Drop a video file here or choose another folder (.mp4, .mkv, .avi, .mov, .webm)";
        }
    }

    private void LibrarySearchBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        LibrarySearchPlaceholder.Visibility = string.IsNullOrEmpty(LibrarySearchBox.Text)
            ? Visibility.Visible
            : Visibility.Collapsed;
        ApplyVideoLibraryFilter();
    }

    private void ApplyVideoLibraryFilter()
    {
        string query = LibrarySearchBox?.Text?.Trim() ?? string.Empty;
        List<VideoFileItem> filtered = string.IsNullOrWhiteSpace(query)
            ? _allFolderVideos.ToList()
            : _allFolderVideos.Where(v =>
                v.FileName.Contains(query, StringComparison.CurrentCultureIgnoreCase) ||
                v.Extension.Contains(query, StringComparison.CurrentCultureIgnoreCase))
                .ToList();

        VideoFilesItemsControl.ItemsSource = filtered;
        if (string.IsNullOrWhiteSpace(query))
        {
            VideoCountText.Text = _allFolderVideos.Count == 1 ? "1 video" : $"{_allFolderVideos.Count} videos";
        }
        else
        {
            VideoCountText.Text = $"{filtered.Count} of {_allFolderVideos.Count}";
        }
    }

    private void InitializePlayerModeToggle()
    {
        UpdatePlaybackTargetUi();
    }

    private void UpdatePlaybackTargetUi()
    {
        if (PlaybackTargetLabel is null)
        {
            return;
        }

        PlaybackTargetLabel.Text = _appSettings.UseBuiltInPlayer
            ? "Player: PlusOne ▾"
            : "Player: External ▾";
    }

    private void PlaybackTargetButton_Click(object sender, RoutedEventArgs e)
    {
        var menu = new ContextMenu();

        var builtInItem = new MenuItem
        {
            Header = "PlusOne Cinema Player  (Multi-Headset Direct Sync)",
            IsChecked = _appSettings.UseBuiltInPlayer
        };
        builtInItem.Click += (_, _) => SetPlaybackMode(useBuiltIn: true);
        menu.Items.Add(builtInItem);

        var externalItem = new MenuItem
        {
            Header = "External System Player  (OS Default / VLC Loopback)",
            IsChecked = !_appSettings.UseBuiltInPlayer
        };
        externalItem.Click += (_, _) => SetPlaybackMode(useBuiltIn: false);
        menu.Items.Add(externalItem);

        OpenToggleableContextMenu(menu, PlaybackTargetButton, PlacementMode.Bottom);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativePoint
    {
        public int X;
        public int Y;
    }

    [DllImport("user32.dll")]
    private static extern bool GetCursorPos(out NativePoint lpPoint);

    private static bool IsPointerOverElement(FrameworkElement element)
    {
        if (!element.IsVisible || PresentationSource.FromVisual(element) is null)
        {
            return false;
        }

        if (!GetCursorPos(out NativePoint screenPt))
        {
            return element.IsMouseOver;
        }

        Point local = element.PointFromScreen(new Point(screenPt.X, screenPt.Y));
        return local.X >= 0 && local.X <= element.ActualWidth &&
               local.Y >= 0 && local.Y <= element.ActualHeight;
    }

    private void OpenToggleableContextMenu(ContextMenu menu, FrameworkElement owner, PlacementMode placement)
    {
        if (ReferenceEquals(_suppressReopenOwner, owner) &&
            Environment.TickCount64 - _suppressReopenTick < 500)
        {
            _suppressReopenOwner = null;
            return;
        }

        _suppressReopenOwner = null;

        if (_activeContextMenu is { IsOpen: true } existing)
        {
            existing.IsOpen = false;
        }

        if (_hookedDropdownOwners.Add(owner))
        {
            owner.MouseLeave += (_, _) =>
            {
                if (ReferenceEquals(_suppressReopenOwner, owner))
                {
                    _suppressReopenOwner = null;
                }
            };
        }

        void OnMenuClosed(object s, RoutedEventArgs args)
        {
            menu.Closed -= OnMenuClosed;
            if (ReferenceEquals(_activeContextMenu, menu))
            {
                _activeContextMenu = null;
            }

            // Use physical screen cursor coordinates because WPF clears/defers IsMouseOver while ContextMenu holds capture
            if (IsPointerOverElement(owner))
            {
                _suppressReopenOwner = owner;
                _suppressReopenTick = Environment.TickCount64;
            }
        }

        menu.Closed += OnMenuClosed;
        _activeContextMenu = menu;
        menu.PlacementTarget = owner;
        menu.Placement = placement;
        menu.IsOpen = true;
    }

    private void SetPlaybackMode(bool useBuiltIn)
    {
        _appSettings.UseBuiltInPlayer = useBuiltIn;
        _settingsService.Save(_appSettings);
        UpdatePlaybackTargetUi();

        _isLoadingSettingsUi = true;
        try
        {
            string modeTag = useBuiltIn ? "BuiltIn" : "External";
            foreach (ComboBoxItem item in PlaybackModeComboBox.Items)
            {
                if (item.Tag is string tag && tag == modeTag)
                {
                    PlaybackModeComboBox.SelectedItem = item;
                    break;
                }
            }
        }
        finally
        {
            _isLoadingSettingsUi = false;
        }
    }

    private async void VideoRow_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is DependencyObject source && HasAncestor<Button>(source))
        {
            return;
        }

        if (sender is FrameworkElement { Tag: VideoFileItem video })
        {
            e.Handled = true;
            await PlayVideoInPreferredModeAsync(video);
        }
    }

    private async void OpenExternalVideoButton_Click(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        if (sender is Button { Tag: VideoFileItem video })
        {
            await LaunchExternalVideoAsync(video);
        }
    }

    private async void WatchVideoButton_Click(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        if (sender is Button { Tag: VideoFileItem video })
        {
            await PlayVideoInPreferredModeAsync(video);
        }
    }

    private async Task PlayVideoInPreferredModeAsync(VideoFileItem video)
    {
        try
        {
            if (_appSettings.UseBuiltInPlayer)
            {
                await OpenVideoInBuiltInPlayerAsync(video);
            }
            else
            {
                await LaunchExternalVideoAsync(video);
            }
        }
        catch (Exception ex)
        {
            MessageBox.Show(
                this,
                $"Unable to open video: {ex.Message}",
                "PlusOne",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
        }
    }

    private async Task LaunchExternalVideoAsync(VideoFileItem video)
    {
        try
        {
            _mediaLibraryService.LaunchVideo(video.FullPath);

            if (!_audioSyncEngine.IsStreaming)
            {
                await StartSharingAsync(silentIfSingleDefault: true);
            }
        }
        catch (Exception ex)
        {
            MessageBox.Show(
                this,
                $"Unable to open video externally: {ex.Message}",
                "PlusOne",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
        }
    }

    private static bool HasAncestor<T>(DependencyObject? node) where T : DependencyObject
    {
        DependencyObject? current = node;
        while (current is not null)
        {
            if (current is T)
            {
                return true;
            }
            current = VisualTreeHelper.GetParent(current);
        }
        return false;
    }

    private void InitializeVlcPlayer()
    {
        if (_libVlc is not null)
        {
            return;
        }

        Core.Initialize();
        _libVlc = new LibVLC("--no-video-title-show");
        _mediaPlayer = new VlcMediaPlayer(_libVlc);

        // Keep explicit delegate references so GC cannot collect them while unmanaged LibVLC calls them.
        _vlcAudioPlayCb = OnVlcAudioPlay;
        _vlcAudioPauseCb = OnVlcAudioPause;
        _vlcAudioResumeCb = OnVlcAudioResume;
        _vlcAudioFlushCb = OnVlcAudioFlush;
        _vlcAudioDrainCb = OnVlcAudioDrain;

        _mediaPlayer.SetAudioFormat("S16N", 48000, 2);
        _mediaPlayer.SetAudioCallbacks(_vlcAudioPlayCb, _vlcAudioPauseCb, _vlcAudioResumeCb, _vlcAudioFlushCb, _vlcAudioDrainCb);

        _mediaPlayer.TimeChanged += MediaPlayer_TimeChanged;
        _mediaPlayer.LengthChanged += MediaPlayer_LengthChanged;
        _mediaPlayer.Playing += (_, _) => Dispatcher.BeginInvoke(() => UpdatePlayerPlayPauseVisual(isPlaying: true));
        _mediaPlayer.Paused += (_, _) => Dispatcher.BeginInvoke(() => UpdatePlayerPlayPauseVisual(isPlaying: false));
        _mediaPlayer.Stopped += (_, _) => Dispatcher.BeginInvoke(() => UpdatePlayerPlayPauseVisual(isPlaying: false));
        _mediaPlayer.EndReached += (_, _) => Dispatcher.BeginInvoke(async () =>
        {
            if (_isLoopEnabled && _currentVideo is not null)
            {
                await OpenVideoInBuiltInPlayerAsync(_currentVideo);
                return;
            }

            UpdatePlayerPlayPauseVisual(isPlaying: false);
            _lastMediaTimeMs = 0;
            PlayerSeekSlider.Value = 0;
            PlayerCurrentTimeText.Text = "00:00";
            FullscreenSeekSlider.Value = 0;
            FullscreenCurrentTimeText.Text = "00:00";
            RefreshTotalOrRemainingTimeDisplay();

            if (_audioSyncEngine.IsDirectPcmMode)
            {
                await _audioSyncEngine.StopAsync();
            }
        });

        PlayerVideoView.MediaPlayer = _mediaPlayer;
    }

    private void DisposeVlcPlayer()
    {
        if (_mediaPlayer is not null)
        {
            try
            {
                _mediaPlayer.Stop();
            }
            catch
            {
                // Ignore stop errors during window shutdown.
            }

            PlayerVideoView.MediaPlayer = null;
            _mediaPlayer.Dispose();
            _mediaPlayer = null;
        }

        _libVlc?.Dispose();
        _libVlc = null;
    }

    private void OnVlcAudioPlay(IntPtr data, IntPtr samples, uint count, long pts)
    {
        if (count == 0 || samples == IntPtr.Zero)
        {
            return;
        }

        int byteCount = checked((int)count * 2 * sizeof(short));
        lock (_vlcPcmLock)
        {
            if (_vlcAudioScratch.Length < byteCount)
            {
                _vlcAudioScratch = new byte[byteCount];
            }

            Marshal.Copy(samples, _vlcAudioScratch, 0, byteCount);
            _audioSyncEngine.PushDirectPcmSamples(_vlcAudioScratch.AsSpan(0, byteCount));
        }
    }

    private void OnVlcAudioPause(IntPtr data, long pts) => _audioSyncEngine.FlushBuffers();
    private void OnVlcAudioResume(IntPtr data, long pts) { }
    private void OnVlcAudioFlush(IntPtr data, long pts) => _audioSyncEngine.FlushBuffers();
    private void OnVlcAudioDrain(IntPtr data) { }

    private async Task OpenVideoInBuiltInPlayerAsync(VideoFileItem video)
    {
        InitializeVlcPlayer();
        if (_libVlc is null || _mediaPlayer is null)
        {
            return;
        }

        List<AudioDeviceItem> targets = GetPlayerTargetDevices();

        if (_syncPulseService.IsPlaying)
        {
            _syncPulseService.Stop();
        }

        _currentVideo = video;
        _lastMediaTimeMs = 0;
        _lastMediaLengthMs = 0;

        PlayerVideoTitleText.Text = video.FileName;
        PlayerAudioBadgeText.Text = $"Direct Sync • {targets.Count} device(s)";
        PlayerSeekSlider.Value = 0;
        PlayerCurrentTimeText.Text = "00:00";
        PlayerTotalTimeText.Text = "00:00";

        FullscreenVideoTitleText.Text = video.FileName;
        FullscreenAudioBadgeText.Text = PlayerAudioBadgeText.Text;
        FullscreenSeekSlider.Value = 0;
        FullscreenCurrentTimeText.Text = "00:00";
        FullscreenTotalTimeText.Text = "00:00";

        SyncMasterVolumeIndicatorsFromTargets(targets);

        HomeViewGrid.Visibility = Visibility.Visible;
        DeviceManagerViewBorder.Visibility = Visibility.Collapsed;
        ContactUsViewBorder.Visibility = Visibility.Collapsed;
        SettingsViewBorder.Visibility = Visibility.Collapsed;

        EmptyFolderPrompt.Visibility = Visibility.Collapsed;
        VideoLibraryPanel.Visibility = Visibility.Collapsed;
        FolderPathBarGrid.Visibility = Visibility.Collapsed;
        SetVideoStageRenderActive(true);

        if (InlinePlayerPanel.Visibility != Visibility.Visible)
        {
            var ease = new QuinticEase { EasingMode = EasingMode.EaseOut };
            var duration = TimeSpan.FromMilliseconds(340);

            InlinePlayerPanel.Visibility = Visibility.Visible;
            InlinePlayerPanel.BeginAnimation(OpacityProperty, null);
            InlinePlayerPanel.Opacity = 0;
            PlayerViewTransform.BeginAnimation(TranslateTransform.YProperty, null);
            PlayerViewTransform.Y = 12;
            PlayerViewScaleTransform.BeginAnimation(ScaleTransform.ScaleXProperty, null);
            PlayerViewScaleTransform.BeginAnimation(ScaleTransform.ScaleYProperty, null);
            PlayerViewScaleTransform.ScaleX = 0.985;
            PlayerViewScaleTransform.ScaleY = 0.985;

            InlinePlayerPanel.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, duration) { EasingFunction = ease });
            PlayerViewTransform.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(12, 0, duration) { EasingFunction = ease });
            PlayerViewScaleTransform.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(0.985, 1, duration) { EasingFunction = ease });
            PlayerViewScaleTransform.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(0.985, 1, duration) { EasingFunction = ease });
        }

        // Start WASAPI output sinks off the UI thread so the card transition stays 60fps smooth.
        await Task.Run(() => _audioSyncEngine.StartDirectPcmAsync(targets, 48000, 2, 16));

        using var media = new Media(_libVlc, new Uri(video.FullPath));
        _mediaPlayer.Play(media);
        UpdatePlayerPlayPauseVisual(isPlaying: true);
    }

    private void MediaPlayer_LengthChanged(object? sender, MediaPlayerLengthChangedEventArgs e)
    {
        Dispatcher.BeginInvoke(() =>
        {
            _lastMediaLengthMs = e.Length;
            RefreshTotalOrRemainingTimeDisplay();
        });
    }

    private void MediaPlayer_TimeChanged(object? sender, MediaPlayerTimeChangedEventArgs e)
    {
        if (_isSeekingSlider || _mediaPlayer is null)
        {
            return;
        }

        long length = _mediaPlayer.Length;
        Dispatcher.BeginInvoke(() =>
        {
            if (_isSeekingSlider)
            {
                return;
            }

            _lastMediaTimeMs = e.Time;
            _lastMediaLengthMs = length > 0 ? length : _lastMediaLengthMs;

            string formattedTime = FormatMediaTime(e.Time);
            PlayerCurrentTimeText.Text = formattedTime;
            FullscreenCurrentTimeText.Text = formattedTime;
            RefreshTotalOrRemainingTimeDisplay();

            if (length > 0)
            {
                double sliderVal = Math.Clamp(e.Time * 1000.0 / length, 0, 1000);
                PlayerSeekSlider.Value = sliderVal;
                FullscreenSeekSlider.Value = sliderVal;
            }
        });
    }

    private void PlayerTotalTime_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        _showRemainingTime = !_showRemainingTime;
        RefreshTotalOrRemainingTimeDisplay();
    }

    private void RefreshTotalOrRemainingTimeDisplay()
    {
        string text;
        if (_lastMediaLengthMs <= 0)
        {
            text = "00:00";
        }
        else if (_showRemainingTime)
        {
            long remaining = Math.Max(0, _lastMediaLengthMs - _lastMediaTimeMs);
            text = "-" + FormatMediaTime(remaining);
        }
        else
        {
            text = FormatMediaTime(_lastMediaLengthMs);
        }

        PlayerTotalTimeText.Text = text;
        FullscreenTotalTimeText.Text = text;
    }

    private static string FormatMediaTime(long milliseconds)
    {
        if (milliseconds <= 0)
        {
            return "00:00";
        }

        var ts = TimeSpan.FromMilliseconds(milliseconds);
        return ts.TotalHours >= 1
            ? ts.ToString(@"h\:mm\:ss")
            : ts.ToString(@"mm\:ss");
    }

    private void UpdatePlayerPlayPauseVisual(bool isPlaying)
    {
        var iconGeometry = (Geometry)FindResource(isPlaying ? "VlcPauseGeometry" : "VlcPlayGeometry");
        PlayerPlayPauseIcon.Data = iconGeometry;
        FullscreenPlayPauseIcon.Data = iconGeometry;
    }

    private async void BackToLibraryButton_Click(object sender, RoutedEventArgs e)
    {
        await ExitPlayerToHomeAsync();
    }

    private async Task ExitPlayerToHomeAsync()
    {
        if (_isFullscreen)
        {
            SetFullscreen(false);
        }

        if (_isTheaterMode)
        {
            SetTheaterMode(false);
        }

        _mediaPlayer?.Stop();
        _currentVideo = null;
        SetVideoStageRenderActive(false);

        if (_audioSyncEngine.IsDirectPcmMode)
        {
            await _audioSyncEngine.StopAsync();
        }

        AnimateElementFadeOut(InlinePlayerPanel, () =>
        {
            FolderPathBarGrid.Visibility = Visibility.Visible;
            if (VideoFilesItemsControl.Items.Count > 0)
            {
                EmptyFolderPrompt.Visibility = Visibility.Collapsed;
                VideoLibraryPanel.Visibility = Visibility.Visible;
                AnimatePageEntrance(VideoLibraryPanel, VideoLibraryTransform);
            }
            else
            {
                VideoLibraryPanel.Visibility = Visibility.Collapsed;
                EmptyFolderPrompt.Visibility = Visibility.Visible;
            }
        });

        HomeNavButton.IsChecked = true;
    }

    private List<AudioDeviceItem> GetPlayerTargetDevices()
    {
        if (_pairedSlots is null || _managedDevices is null || _audioDeviceService is null)
        {
            return new List<AudioDeviceItem>();
        }

        List<AudioDeviceItem> targets = _pairedSlots
            .Where(s => s is not null)
            .Cast<AudioDeviceItem>()
            .ToList();

        if (targets.Count == 0)
        {
            targets = _managedDevices.ToList();
        }

        if (targets.Count == 0 && _audioDeviceService.GetDefaultOutputDevice() is { } fallbackDefault)
        {
            targets.Add(fallbackDefault);
        }

        return targets;
    }

    private async void PlayerPlayPause_Click(object sender, RoutedEventArgs e)
    {
        if (_mediaPlayer is null)
        {
            return;
        }

        if (_mediaPlayer.IsPlaying)
        {
            _mediaPlayer.Pause();
        }
        else
        {
            if (!_audioSyncEngine.IsStreaming)
            {
                await _audioSyncEngine.StartDirectPcmAsync(GetPlayerTargetDevices(), 48000, 2, 16);
            }
            _mediaPlayer.Play();
        }
    }

    private async void PlayerStop_Click(object sender, RoutedEventArgs e)
    {
        _mediaPlayer?.Stop();
        PlayerSeekSlider.Value = 0;
        PlayerCurrentTimeText.Text = "00:00";
        FullscreenSeekSlider.Value = 0;
        FullscreenCurrentTimeText.Text = "00:00";

        if (_audioSyncEngine.IsDirectPcmMode)
        {
            await _audioSyncEngine.StopAsync();
        }
    }

    private async void PlayerPreviousMedia_Click(object sender, RoutedEventArgs e)
    {
        if (_mediaPlayer is not null && _mediaPlayer.Time > 3000)
        {
            _mediaPlayer.Time = 0;
            _lastMediaTimeMs = 0;
            PlayerCurrentTimeText.Text = "00:00";
            FullscreenCurrentTimeText.Text = "00:00";
            PlayerSeekSlider.Value = 0;
            FullscreenSeekSlider.Value = 0;
            return;
        }

        await NavigatePlaylistAsync(-1);
    }

    private async void PlayerNextMedia_Click(object sender, RoutedEventArgs e)
    {
        await NavigatePlaylistAsync(1);
    }

    private async Task NavigatePlaylistAsync(int step)
    {
        if (_allFolderVideos.Count == 0)
        {
            return;
        }

        int currentIndex = -1;
        if (_currentVideo is not null)
        {
            for (int i = 0; i < _allFolderVideos.Count; i++)
            {
                if (string.Equals(_allFolderVideos[i].FullPath, _currentVideo.FullPath, StringComparison.OrdinalIgnoreCase))
                {
                    currentIndex = i;
                    break;
                }
            }
        }

        int nextIndex = currentIndex < 0
            ? 0
            : (currentIndex + step + _allFolderVideos.Count) % _allFolderVideos.Count;

        await OpenVideoInBuiltInPlayerAsync(_allFolderVideos[nextIndex]);
    }

    private void LoopToggle_Changed(object sender, RoutedEventArgs e)
    {
        if (sender is not ToggleButton toggle)
        {
            return;
        }

        bool enabled = toggle.IsChecked == true;
        if (_isLoopEnabled == enabled)
        {
            return;
        }

        _isLoopEnabled = enabled;
        PlayerLoopToggle.IsChecked = enabled;
        FullscreenLoopToggle.IsChecked = enabled;
    }

    private void PlayerMuteButton_Click(object sender, RoutedEventArgs e)
    {
        List<AudioDeviceItem> targets = GetPlayerTargetDevices();
        if (targets.Count == 0)
        {
            return;
        }

        bool anyUnmuted = targets.Any(d => !d.IsMuted);
        foreach (AudioDeviceItem device in targets)
        {
            device.IsMuted = anyUnmuted;
        }

        SyncMasterVolumeIndicatorsFromTargets(targets);
    }

    private void MasterVolumeSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (!IsLoaded || _audioDeviceService is null || _isSyncingMasterVolume ||
            PlayerMasterVolumeSlider is null || FullscreenMasterVolumeSlider is null)
        {
            return;
        }

        double rounded = Math.Round(e.NewValue);
        List<AudioDeviceItem> targets = GetPlayerTargetDevices();

        _isSyncingMasterVolume = true;
        try
        {
            foreach (AudioDeviceItem device in targets)
            {
                if (rounded <= 0)
                {
                    device.IsMuted = true;
                }
                else
                {
                    device.IsMuted = false;
                    device.EffectiveVolume = rounded;
                }
            }

            ApplyMasterVolumeVisuals(rounded, isMuted: rounded <= 0);
        }
        finally
        {
            _isSyncingMasterVolume = false;
        }
    }

    private void SyncMasterVolumeIndicatorsFromTargets(List<AudioDeviceItem> targets)
    {
        if (PlayerMasterVolumeSlider is null || FullscreenMasterVolumeSlider is null)
        {
            return;
        }

        bool allMuted = targets.Count > 0 && targets.All(d => d.IsMuted);
        double avg = targets.Count > 0
            ? targets.Average(d => d.EffectiveVolume)
            : 68;

        _isSyncingMasterVolume = true;
        try
        {
            ApplyMasterVolumeVisuals(Math.Round(avg), allMuted || avg <= 0);
        }
        finally
        {
            _isSyncingMasterVolume = false;
        }
    }

    private void ApplyMasterVolumeVisuals(double volume, bool isMuted)
    {
        PlayerMasterVolumeSlider.Value = volume;
        FullscreenMasterVolumeSlider.Value = volume;
        string pct = $"{Math.Round(volume):0}%";
        PlayerMasterVolumeText.Text = pct;
        FullscreenMasterVolumeText.Text = pct;

        var icon = (Geometry)FindResource(isMuted ? "VlcVolumeMuteGeometry" : "VlcVolumeHighGeometry");
        PlayerMuteIcon.Data = icon;
        FullscreenMuteIcon.Data = icon;
    }
    private void PlayerSkipBack_Click(object sender, RoutedEventArgs e) => SeekRelativeMs(-10_000);
    private void PlayerSkipForward_Click(object sender, RoutedEventArgs e) => SeekRelativeMs(10_000);

    private void SeekRelativeMs(long deltaMs)
    {
        if (_mediaPlayer is null || _mediaPlayer.Length <= 0)
        {
            return;
        }

        long target = Math.Clamp(_mediaPlayer.Time + deltaMs, 0, _mediaPlayer.Length);
        _mediaPlayer.Time = target;
        _lastMediaTimeMs = target;
        _lastMediaLengthMs = _mediaPlayer.Length;
        string formatted = FormatMediaTime(target);
        double sliderValue = target * 1000.0 / _mediaPlayer.Length;

        PlayerCurrentTimeText.Text = formatted;
        PlayerSeekSlider.Value = sliderValue;
        FullscreenCurrentTimeText.Text = formatted;
        FullscreenSeekSlider.Value = sliderValue;
        RefreshTotalOrRemainingTimeDisplay();
    }

    private void PlayerSeekSlider_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        _isSeekingSlider = true;
    }

    private void PlayerSeekSlider_PreviewMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        CommitSeekFromSlider(PlayerSeekSlider);
    }

    private void FullscreenSeekSlider_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        _isSeekingSlider = true;
        _fullscreenHudTimer.Stop();
    }

    private void FullscreenSeekSlider_PreviewMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        CommitSeekFromSlider(FullscreenSeekSlider);
        if (_isFullscreen && _isFullscreenHudVisible)
        {
            _fullscreenHudTimer.Stop();
            _fullscreenHudTimer.Start();
        }
    }

    private void CommitSeekFromSlider(Slider sourceSlider)
    {
        if (_mediaPlayer is not null && _mediaPlayer.Length > 0)
        {
            long targetTime = (long)(sourceSlider.Value / 1000.0 * _mediaPlayer.Length);
            _mediaPlayer.Time = Math.Clamp(targetTime, 0, _mediaPlayer.Length);
            string formatted = FormatMediaTime(_mediaPlayer.Time);
            double syncedValue = Math.Clamp(_mediaPlayer.Time * 1000.0 / _mediaPlayer.Length, 0, 1000);

            PlayerCurrentTimeText.Text = formatted;
            PlayerSeekSlider.Value = syncedValue;
            FullscreenCurrentTimeText.Text = formatted;
            FullscreenSeekSlider.Value = syncedValue;
        }
        _isSeekingSlider = false;
    }

    private void AudioTrackButton_Click(object sender, RoutedEventArgs e) => ShowAudioTrackMenu(AudioTrackButton);
    private void FullscreenAudioTrackButton_Click(object sender, RoutedEventArgs e) => ShowAudioTrackMenu(FullscreenAudioTrackButton);

    private void ShowAudioTrackMenu(FrameworkElement placementTarget)
    {
        if (_mediaPlayer is null)
        {
            return;
        }

        var menu = new ContextMenu();
        TrackDescription[] tracks = _mediaPlayer.AudioTrackDescription ?? Array.Empty<TrackDescription>();
        int currentTrack = _mediaPlayer.AudioTrack;

        foreach (TrackDescription track in tracks)
        {
            var item = new MenuItem
            {
                Header = string.IsNullOrWhiteSpace(track.Name) ? $"Track {track.Id}" : track.Name,
                IsChecked = track.Id == currentTrack
            };
            int trackId = track.Id;
            item.Click += (_, _) => _mediaPlayer.SetAudioTrack(trackId);
            menu.Items.Add(item);
        }

        if (menu.Items.Count == 0)
        {
            menu.Items.Add(new MenuItem { Header = "No alternate audio tracks", IsEnabled = false });
        }

        OpenToggleableContextMenu(menu, placementTarget, PlacementMode.Top);
    }

    private void SubtitleTrackButton_Click(object sender, RoutedEventArgs e) => ShowSubtitleTrackMenu(SubtitleTrackButton);
    private void FullscreenSubtitleTrackButton_Click(object sender, RoutedEventArgs e) => ShowSubtitleTrackMenu(FullscreenSubtitleTrackButton);

    private void ShowSubtitleTrackMenu(FrameworkElement placementTarget)
    {
        if (_mediaPlayer is null)
        {
            return;
        }

        var menu = new ContextMenu();
        TrackDescription[] tracks = _mediaPlayer.SpuDescription ?? Array.Empty<TrackDescription>();
        int currentSpu = _mediaPlayer.Spu;

        foreach (TrackDescription track in tracks)
        {
            var item = new MenuItem
            {
                Header = string.IsNullOrWhiteSpace(track.Name) ? $"Subtitle {track.Id}" : track.Name,
                IsChecked = track.Id == currentSpu
            };
            int spuId = track.Id;
            item.Click += (_, _) => _mediaPlayer.SetSpu(spuId);
            menu.Items.Add(item);
        }

        if (menu.Items.Count == 0)
        {
            menu.Items.Add(new MenuItem { Header = "No subtitle tracks available", IsEnabled = false });
        }

        OpenToggleableContextMenu(menu, placementTarget, PlacementMode.Top);
    }

    private void QuickSyncHudButton_Click(object sender, RoutedEventArgs e)
    {
        bool open = QuickSyncDrawer.Visibility != Visibility.Visible || QuickSyncDrawer.Width < 150;
        var duration = TimeSpan.FromMilliseconds(300);
        var ease = new QuinticEase { EasingMode = EasingMode.EaseOut };

        if (open)
        {
            QuickSyncDrawer.Visibility = Visibility.Visible;
            QuickSyncDrawer.Margin = new Thickness(14, 0, 0, 0);

            var widthAnim = new DoubleAnimation(QuickSyncDrawer.ActualWidth, 300, duration) { EasingFunction = ease };
            var opacityAnim = new DoubleAnimation(QuickSyncDrawer.Opacity, 1, TimeSpan.FromMilliseconds(240)) { EasingFunction = ease };

            QuickSyncDrawer.BeginAnimation(WidthProperty, widthAnim);
            QuickSyncDrawer.BeginAnimation(OpacityProperty, opacityAnim);
        }
        else
        {
            var widthAnim = new DoubleAnimation(QuickSyncDrawer.ActualWidth, 0, duration) { EasingFunction = ease };
            var opacityAnim = new DoubleAnimation(QuickSyncDrawer.Opacity, 0, TimeSpan.FromMilliseconds(180)) { EasingFunction = ease };
            widthAnim.Completed += (_, _) =>
            {
                QuickSyncDrawer.Visibility = Visibility.Collapsed;
                QuickSyncDrawer.Margin = new Thickness(0);
            };

            QuickSyncDrawer.BeginAnimation(WidthProperty, widthAnim);
            QuickSyncDrawer.BeginAnimation(OpacityProperty, opacityAnim);

            if (_isFullscreen && _isFullscreenHudVisible)
            {
                _fullscreenHudTimer.Stop();
                _fullscreenHudTimer.Start();
            }
        }
    }

    private void TheaterModeButton_Click(object sender, RoutedEventArgs e) => SetTheaterMode(!_isTheaterMode);

    private void SetTheaterMode(bool theater)
    {
        if (_isTheaterMode == theater)
        {
            return;
        }

        _isTheaterMode = theater;
        TheaterModeButtonText.Text = theater ? "Collapse" : "Expand";

        if (_isFullscreen)
        {
            return;
        }

        var duration = TimeSpan.FromMilliseconds(320);
        var ease = new QuinticEase { EasingMode = EasingMode.EaseOut };

        if (theater)
        {
            var scaleAnim = new DoubleAnimation(1, 0, duration) { EasingFunction = ease };
            var fadeAnim = new DoubleAnimation(BluetoothDevicesCardBorder.Opacity, 0, TimeSpan.FromMilliseconds(200)) { EasingFunction = ease };
            var marginAnim = new ThicknessAnimation(new Thickness(0, 18, 0, 0), new Thickness(0), duration) { EasingFunction = ease };
            scaleAnim.Completed += (_, _) =>
            {
                if (_isTheaterMode && !_isFullscreen)
                {
                    BluetoothDevicesCardBorder.Visibility = Visibility.Collapsed;
                }
            };

            BluetoothCardScaleTransform.BeginAnimation(ScaleTransform.ScaleYProperty, scaleAnim);
            BluetoothDevicesCardBorder.BeginAnimation(OpacityProperty, fadeAnim);
            BluetoothDevicesCardBorder.BeginAnimation(MarginProperty, marginAnim);
        }
        else
        {
            BluetoothDevicesCardBorder.Visibility = Visibility.Visible;
            BluetoothCardScaleTransform.ScaleY = 0;
            BluetoothDevicesCardBorder.Opacity = 0;

            var scaleAnim = new DoubleAnimation(0, 1, duration) { EasingFunction = ease };
            var fadeAnim = new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(260)) { EasingFunction = ease };
            var marginAnim = new ThicknessAnimation(new Thickness(0), new Thickness(0, 18, 0, 0), duration) { EasingFunction = ease };

            BluetoothCardScaleTransform.BeginAnimation(ScaleTransform.ScaleYProperty, scaleAnim);
            BluetoothDevicesCardBorder.BeginAnimation(OpacityProperty, fadeAnim);
            BluetoothDevicesCardBorder.BeginAnimation(MarginProperty, marginAnim);
        }
    }

    private void FullscreenButton_Click(object sender, RoutedEventArgs e) => SetFullscreen(!_isFullscreen);

    private void SetFullscreen(bool fullscreen)
    {
        if (fullscreen && !IsVideoPlayerStageActive())
        {
            return;
        }

        if (_isFullscreen == fullscreen)
        {
            return;
        }

        _isFullscreen = fullscreen;
        PlayerFullscreenIcon.Data = (Geometry)FindResource(
            fullscreen ? "VlcFullscreenExitGeometry" : "VlcFullscreenEnterGeometry");

        if (fullscreen)
        {
            _preFullscreenWindowState = WindowState;
            TopNavGrid.Visibility = Visibility.Collapsed;
            BluetoothDevicesCardBorder.Visibility = Visibility.Collapsed;
            PlayerHeaderBar.Visibility = Visibility.Collapsed;
            PlayerTransportBar.Visibility = Visibility.Collapsed;
            RootLayoutGrid.Margin = new Thickness(0);
            Grid.SetRow(HomeViewGrid, 0);
            Grid.SetRowSpan(HomeViewGrid, 2);
            HomeTopCardBorder.Margin = new Thickness(0);
            HomeTopCardBorder.CornerRadius = new CornerRadius(0);
            HomeTopCardBorder.BorderThickness = new Thickness(0);
            InlinePlayerPanel.CornerRadius = new CornerRadius(0);
            PlayerStageContainer.Margin = new Thickness(0);
            VideoStageBorder.CornerRadius = new CornerRadius(0);
            WindowStyle = WindowStyle.None;
            WindowState = WindowState.Maximized;

            // Keep top & bottom floating HUD completely hidden until deliberate mouse movement
            _fullscreenHudTimer.Stop();
            _isFullscreenHudVisible = false;
            _hasLastFullscreenMousePos = false;
            FullscreenHudOverlay.BeginAnimation(OpacityProperty, null);
            FullscreenTopHudTransform.BeginAnimation(TranslateTransform.YProperty, null);
            FullscreenBottomHudTransform.BeginAnimation(TranslateTransform.YProperty, null);
            FullscreenHudOverlay.Opacity = 0;
            FullscreenHudOverlay.IsHitTestVisible = false;
            FullscreenHudOverlay.Visibility = Visibility.Collapsed;
            FullscreenTopHudTransform.Y = -24;
            FullscreenBottomHudTransform.Y = 24;
            VideoViewOverlayGrid.Cursor = Cursors.None;

            Dispatcher.BeginInvoke(DispatcherPriority.Input, () => VideoViewOverlayGrid.Focus());
        }
        else
        {
            _fullscreenHudTimer.Stop();
            _isFullscreenHudVisible = false;
            _hasLastFullscreenMousePos = false;
            FullscreenHudOverlay.BeginAnimation(OpacityProperty, null);
            FullscreenTopHudTransform.BeginAnimation(TranslateTransform.YProperty, null);
            FullscreenBottomHudTransform.BeginAnimation(TranslateTransform.YProperty, null);
            FullscreenHudOverlay.Opacity = 0;
            FullscreenHudOverlay.IsHitTestVisible = false;
            FullscreenHudOverlay.Visibility = Visibility.Collapsed;
            VideoViewOverlayGrid.Cursor = null;

            WindowStyle = WindowStyle.SingleBorderWindow;
            WindowState = _preFullscreenWindowState;
            TopNavGrid.Visibility = Visibility.Visible;
            PlayerHeaderBar.Visibility = Visibility.Visible;
            PlayerTransportBar.Visibility = Visibility.Visible;
            RootLayoutGrid.Margin = new Thickness(36, 20, 36, 24);
            Grid.SetRow(HomeViewGrid, 1);
            Grid.SetRowSpan(HomeViewGrid, 1);
            HomeTopCardBorder.Margin = new Thickness(0, 18, 0, 0);
            HomeTopCardBorder.CornerRadius = new CornerRadius(22);
            HomeTopCardBorder.BorderThickness = new Thickness(1);
            InlinePlayerPanel.CornerRadius = new CornerRadius(21);
            PlayerStageContainer.Margin = new Thickness(24, 0, 24, 0);
            VideoStageBorder.CornerRadius = new CornerRadius(16);

            if (_isTheaterMode)
            {
                BluetoothDevicesCardBorder.Visibility = Visibility.Collapsed;
            }
            else
            {
                BluetoothDevicesCardBorder.BeginAnimation(MarginProperty, null);
                BluetoothDevicesCardBorder.BeginAnimation(OpacityProperty, null);
                BluetoothCardScaleTransform.BeginAnimation(ScaleTransform.ScaleYProperty, null);
                BluetoothDevicesCardBorder.Margin = new Thickness(0, 18, 0, 0);
                BluetoothDevicesCardBorder.Opacity = 1;
                BluetoothCardScaleTransform.ScaleY = 1;
                BluetoothDevicesCardBorder.Visibility = Visibility.Visible;
            }
        }
    }

    private void VideoViewOverlayGrid_MouseMove(object sender, MouseEventArgs e)
    {
        if (!_isFullscreen || !IsVideoPlayerStageActive())
        {
            return;
        }

        Point currentPos = e.GetPosition(VideoViewOverlayGrid);
        if (!_hasLastFullscreenMousePos)
        {
            // Ignore the first layout/activation MouseMove so fullscreen opens clean with hidden panels
            _lastFullscreenMousePos = currentPos;
            _hasLastFullscreenMousePos = true;
            return;
        }

        double dx = currentPos.X - _lastFullscreenMousePos.X;
        double dy = currentPos.Y - _lastFullscreenMousePos.Y;
        if (Math.Abs(dx) < 3.0 && Math.Abs(dy) < 3.0)
        {
            return;
        }

        _lastFullscreenMousePos = currentPos;
        SetFullscreenHudVisible(true);
        _fullscreenHudTimer.Stop();
        _fullscreenHudTimer.Start();
    }

    private void VideoViewOverlayGrid_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (!IsVideoPlayerStageActive())
        {
            return;
        }

        var source = e.OriginalSource as DependencyObject;
        if (source is not null &&
            (IsDescendantOf(source, FullscreenTopHud) || IsDescendantOf(source, FullscreenBottomHud)))
        {
            return;
        }

        VideoViewOverlayGrid.Focus();
        if (e.ClickCount == 2)
        {
            SetFullscreen(!_isFullscreen);
            e.Handled = true;
        }
    }

    private void FullscreenHudTimer_Tick(object? sender, EventArgs e)
    {
        if (!_isFullscreen)
        {
            _fullscreenHudTimer.Stop();
            return;
        }

        if (_isSeekingSlider ||
            FullscreenTopHud.IsMouseOver ||
            FullscreenBottomHud.IsMouseOver ||
            QuickSyncDrawer.Visibility == Visibility.Visible)
        {
            return;
        }

        _fullscreenHudTimer.Stop();
        SetFullscreenHudVisible(false);
    }

    private void SetFullscreenHudVisible(bool visible)
    {
        if (_isFullscreenHudVisible == visible)
        {
            return;
        }

        _isFullscreenHudVisible = visible;

        if (visible)
        {
            VideoViewOverlayGrid.Cursor = null;
            FullscreenHudOverlay.Visibility = Visibility.Visible;
            FullscreenHudOverlay.IsHitTestVisible = true;

            var ease = new QuinticEase { EasingMode = EasingMode.EaseOut };
            var fadeDuration = TimeSpan.FromMilliseconds(220);
            var slideDuration = TimeSpan.FromMilliseconds(260);

            FullscreenHudOverlay.BeginAnimation(
                OpacityProperty,
                new DoubleAnimation(FullscreenHudOverlay.Opacity, 1, fadeDuration) { EasingFunction = ease });
            FullscreenTopHudTransform.BeginAnimation(
                TranslateTransform.YProperty,
                new DoubleAnimation(FullscreenTopHudTransform.Y, 0, slideDuration) { EasingFunction = ease });
            FullscreenBottomHudTransform.BeginAnimation(
                TranslateTransform.YProperty,
                new DoubleAnimation(FullscreenBottomHudTransform.Y, 0, slideDuration) { EasingFunction = ease });
        }
        else
        {
            VideoViewOverlayGrid.Cursor = Cursors.None;
            FullscreenHudOverlay.IsHitTestVisible = false;

            var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
            var fadeDuration = TimeSpan.FromMilliseconds(320);

            var fadeOut = new DoubleAnimation(FullscreenHudOverlay.Opacity, 0, fadeDuration) { EasingFunction = ease };
            fadeOut.Completed += (_, _) =>
            {
                if (!_isFullscreenHudVisible)
                {
                    FullscreenHudOverlay.Visibility = Visibility.Collapsed;
                }
            };

            FullscreenHudOverlay.BeginAnimation(OpacityProperty, fadeOut);
            FullscreenTopHudTransform.BeginAnimation(
                TranslateTransform.YProperty,
                new DoubleAnimation(FullscreenTopHudTransform.Y, -24, fadeDuration) { EasingFunction = ease });
            FullscreenBottomHudTransform.BeginAnimation(
                TranslateTransform.YProperty,
                new DoubleAnimation(FullscreenBottomHudTransform.Y, 24, fadeDuration) { EasingFunction = ease });
        }
    }

    private static bool IsDescendantOf(DependencyObject node, DependencyObject ancestor)
    {
        DependencyObject? current = node;
        while (current is not null)
        {
            if (ReferenceEquals(current, ancestor))
            {
                return true;
            }
            current = VisualTreeHelper.GetParent(current);
        }
        return false;
    }

    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (!IsVideoPlayerStageActive())
        {
            return;
        }

        switch (e.Key)
        {
            case Key.Space:
                PlayerPlayPause_Click(sender, e);
                e.Handled = true;
                break;
            case Key.Left:
                SeekRelativeMs(-10_000);
                e.Handled = true;
                break;
            case Key.Right:
                SeekRelativeMs(10_000);
                e.Handled = true;
                break;
            case Key.F:
                SetFullscreen(!_isFullscreen);
                e.Handled = true;
                break;
            case Key.Escape when _isFullscreen:
                SetFullscreen(false);
                e.Handled = true;
                break;
        }
    }

    private async void ShareAudioButton_Click(object sender, RoutedEventArgs e)
    {
        if (_isTogglingStream)
        {
            return;
        }

        _isTogglingStream = true;
        ShareAudioButton.IsEnabled = false;
        DeviceManagerShareButton.IsEnabled = false;

        try
        {
            if (_audioSyncEngine.IsStreaming)
            {
                await _audioSyncEngine.StopAsync();
            }
            else
            {
                await StartSharingAsync(silentIfSingleDefault: false);
            }
        }
        finally
        {
            ShareAudioButton.IsEnabled = true;
            DeviceManagerShareButton.IsEnabled = true;
            _isTogglingStream = false;
        }
    }

    private async Task StartSharingAsync(bool silentIfSingleDefault)
    {
        List<AudioDeviceItem> targets = _pairedSlots
            .Where(s => s is not null)
            .Cast<AudioDeviceItem>()
            .ToList();

        if (targets.Count == 0)
        {
            targets = _managedDevices.ToList();
        }

        string? preferredCaptureId = string.IsNullOrWhiteSpace(_appSettings.LoopbackDeviceId)
            ? null
            : _appSettings.LoopbackDeviceId;

        AudioDeviceItem? defaultCapture = _audioDeviceService.GetDefaultOutputDevice();
        string? effectiveCaptureId = preferredCaptureId ?? defaultCapture?.DeviceId;

        bool hasSecondaryTarget = targets.Any(
            t => string.IsNullOrWhiteSpace(effectiveCaptureId) ||
                 !string.Equals(t.DeviceId, effectiveCaptureId, StringComparison.OrdinalIgnoreCase));

        if (targets.Count == 0 || !hasSecondaryTarget)
        {
            if (!silentIfSingleDefault)
            {
                MessageBox.Show(
                    this,
                    "Your default audio device already plays system audio directly.\n\nConnect and select at least one secondary audio device (such as Bluetooth earbuds or USB headphones) to mirror audio.",
                    "PlusOne — Select Secondary Device",
                    MessageBoxButton.OK,
                    MessageBoxImage.Information);
            }
            return;
        }

        await _audioSyncEngine.StartAsync(targets, effectiveCaptureId);
    }

    private void MoreOptionsButton_Click(object sender, RoutedEventArgs e)
    {
        if (MoreOptionsButton.ContextMenu is null)
        {
            return;
        }

        OpenToggleableContextMenu(MoreOptionsButton.ContextMenu, MoreOptionsButton, PlacementMode.Bottom);
    }

    private void DeviceSlotButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button slotButton || slotButton.Tag is not string tagText || !int.TryParse(tagText, out int slotIndex))
        {
            return;
        }

        if (slotIndex < 0 || slotIndex >= _deviceNameLabels.Length)
        {
            return;
        }

        _availableDevices = _audioDeviceService.GetOutputDevices();
        var pickerMenu = new ContextMenu();

        foreach (AudioDeviceItem device in _availableDevices)
        {
            bool isCurrentSlot = _pairedSlots[slotIndex] is { } current &&
                                 string.Equals(current.DeviceId, device.DeviceId, StringComparison.OrdinalIgnoreCase);

            var item = new MenuItem
            {
                Header = $"{device.Name}  •  {device.ConnectionType}",
                IsChecked = isCurrentSlot
            };
            item.Click += (_, _) =>
            {
                AssignDeviceToSlot(slotIndex, device);
                UpdateIslandStatus();
            };
            pickerMenu.Items.Add(item);
        }

        if (_availableDevices.Count == 0)
        {
            pickerMenu.Items.Add(new MenuItem
            {
                Header = "No active audio output devices found",
                IsEnabled = false
            });
        }

        if (_pairedSlots[slotIndex] is not null)
        {
            pickerMenu.Items.Add(new Separator());
            var disconnectItem = new MenuItem { Header = "Disconnect Slot" };
            disconnectItem.Click += (_, _) =>
            {
                ClearSlot(slotIndex);
                UpdateIslandStatus();
            };
            pickerMenu.Items.Add(disconnectItem);
        }

        pickerMenu.Items.Add(new Separator());
        var btSettingsItem = new MenuItem { Header = "Open Windows Bluetooth Settings..." };
        btSettingsItem.Click += (_, _) => AudioDeviceService.OpenWindowsBluetoothSettings();
        pickerMenu.Items.Add(btSettingsItem);

        OpenToggleableContextMenu(pickerMenu, slotButton, PlacementMode.Bottom);
    }

    private void ScanDevicesMenuItem_Click(object sender, RoutedEventArgs e)
    {
        RefreshAudioDevices(autoPopulateManaged: false);

        int totalCount = _availableDevices.Count;
        int btCount = _availableDevices.Count(d => d.ConnectionType == "Bluetooth");

        MessageBoxResult result = MessageBox.Show(
            this,
            $"Detected {totalCount} active audio output device(s) ({btCount} Bluetooth).\n\nWant to open Windows Bluetooth Settings to pair a new headset or earbuds?",
            "PlusOne — Device Scan",
            MessageBoxButton.YesNo,
            MessageBoxImage.Information);

        if (result == MessageBoxResult.Yes)
        {
            AudioDeviceService.OpenWindowsBluetoothSettings();
        }
    }

    private void ClearDevicesMenuItem_Click(object sender, RoutedEventArgs e)
    {
        for (int i = 0; i < _pairedSlots.Length; i++)
        {
            ClearSlot(i);
        }

        UpdateIslandStatus();
    }

    private void ManageDevicesButton_Click(object sender, RoutedEventArgs e)
    {
        _availableDevices = _audioDeviceService.GetOutputDevices();
        var menu = new ContextMenu();

        var hiddenDevices = _availableDevices
            .Where(d => !_managedDevices.Any(m => string.Equals(m.DeviceId, d.DeviceId, StringComparison.OrdinalIgnoreCase)))
            .ToList();

        if (hiddenDevices.Count > 0)
        {
            foreach (AudioDeviceItem device in hiddenDevices)
            {
                var addItem = new MenuItem
                {
                    Header = $"Add {device.Name}  •  {device.ConnectionType}"
                };
                addItem.Click += (_, _) =>
                {
                    AddManagedDevice(device);
                    if (_audioSyncEngine.IsStreaming)
                    {
                        _audioSyncEngine.AddDevice(device);
                    }
                };
                menu.Items.Add(addItem);
            }
            menu.Items.Add(new Separator());
        }

        var rescanItem = new MenuItem { Header = "Rescan Windows Audio Devices" };
        rescanItem.Click += (_, _) => RefreshAudioDevices(autoPopulateManaged: false);
        menu.Items.Add(rescanItem);

        var btItem = new MenuItem { Header = "Open Windows Bluetooth Settings..." };
        btItem.Click += (_, _) => AudioDeviceService.OpenWindowsBluetoothSettings();
        menu.Items.Add(btItem);

        OpenToggleableContextMenu(menu, ManageDevicesButton, PlacementMode.Bottom);
    }

    private void RemoveDeviceCard_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: AudioDeviceItem device })
        {
            int index = _managedDevices.IndexOf(device);
            if (index >= 0)
            {
                RemoveManagedDeviceAt(index);
            }

            for (int i = 0; i < _pairedSlots.Length; i++)
            {
                if (_pairedSlots[i] is { } slot &&
                    string.Equals(slot.DeviceId, device.DeviceId, StringComparison.OrdinalIgnoreCase))
                {
                    ClearSlot(i);
                }
            }

            UpdateIslandStatus();
        }
    }

    private void ToggleMute_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: AudioDeviceItem device })
        {
            device.ToggleMuteSmart();
        }
    }

    private void DecreaseSync_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: AudioDeviceItem device })
        {
            device.SyncOffsetMs -= 10;
        }
    }

    private void IncreaseSync_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: AudioDeviceItem device })
        {
            device.SyncOffsetMs += 10;
        }
    }

    private void SettingsButton_Click(object sender, RoutedEventArgs e)
    {
        if (_isFullscreen)
        {
            SetFullscreen(false);
        }

        if (SettingsViewBorder.Visibility == Visibility.Visible)
        {
            CloseSettingsButton_Click(sender, e);
            return;
        }

        if (InlinePlayerPanel.Visibility == Visibility.Visible && _mediaPlayer?.IsPlaying == true)
        {
            _mediaPlayer.Pause();
        }

        SetVideoStageRenderActive(false);
        PopulateSettingsUi();

        _isSyncingNavState = true;
        try
        {
            HomeNavButton.IsChecked = false;
            DeviceManagerNavButton.IsChecked = false;
            ContactUsNavButton.IsChecked = false;
            IslandActiveLabel.Text = "Settings";
            IslandActiveIcon.Data = (Geometry)FindResource("GearIconGeometry");
        }
        finally
        {
            _isSyncingNavState = false;
        }

        SettingsButton.Background = (Brush)FindResource("InsetSurfaceHoverBrush");
        SettingsButton.BorderBrush = (Brush)FindResource("PrimaryDarkBrush");

        HomeViewGrid.Visibility = Visibility.Collapsed;
        DeviceManagerViewBorder.Visibility = Visibility.Collapsed;
        ContactUsViewBorder.Visibility = Visibility.Collapsed;
        SettingsViewBorder.Visibility = Visibility.Visible;
        AnimatePageEntrance(SettingsViewBorder, SettingsTransform);
    }

    private void CloseSettingsButton_Click(object sender, RoutedEventArgs e)
    {
        RadioButton targetTab = _lastMainTab switch
        {
            "Device Manager" => DeviceManagerNavButton,
            "Contact Us" => ContactUsNavButton,
            _ => HomeNavButton
        };

        targetTab.IsChecked = true;
    }

    private void PopulateSettingsUi()
    {
        _isLoadingSettingsUi = true;
        try
        {
            _availableDevices = _audioDeviceService.GetOutputDevices();
            LoopbackSourceComboBox.Items.Clear();

            var autoItem = new ComboBoxItem
            {
                Content = "System Default Output (Auto)",
                Tag = string.Empty
            };
            LoopbackSourceComboBox.Items.Add(autoItem);

            ComboBoxItem selectedSource = autoItem;
            foreach (AudioDeviceItem device in _availableDevices)
            {
                var item = new ComboBoxItem
                {
                    Content = $"{device.Name} ({device.ConnectionType})",
                    Tag = device.DeviceId
                };
                LoopbackSourceComboBox.Items.Add(item);

                if (string.Equals(device.DeviceId, _appSettings.LoopbackDeviceId, StringComparison.OrdinalIgnoreCase))
                {
                    selectedSource = item;
                }
            }
            LoopbackSourceComboBox.SelectedItem = selectedSource;

            foreach (ComboBoxItem item in BufferLatencyComboBox.Items)
            {
                if (item.Tag is string tag && int.TryParse(tag, out int latency) && latency == _appSettings.BufferLatencyMs)
                {
                    BufferLatencyComboBox.SelectedItem = item;
                    break;
                }
            }

            if (BufferLatencyComboBox.SelectedItem is null && BufferLatencyComboBox.Items.Count > 1)
            {
                BufferLatencyComboBox.SelectedIndex = 1;
            }

            string modeTag = _appSettings.UseBuiltInPlayer ? "BuiltIn" : "External";
            foreach (ComboBoxItem item in PlaybackModeComboBox.Items)
            {
                if (item.Tag is string tag && tag == modeTag)
                {
                    PlaybackModeComboBox.SelectedItem = item;
                    break;
                }
            }

            UpdateSavedProfilesSummary();
        }
        finally
        {
            _isLoadingSettingsUi = false;
        }
    }

    private void PlaybackModeComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_isLoadingSettingsUi || PlaybackModeComboBox.SelectedItem is not ComboBoxItem item)
        {
            return;
        }

        bool useBuiltIn = (item.Tag as string) != "External";
        _appSettings.UseBuiltInPlayer = useBuiltIn;
        _settingsService.Save(_appSettings);
        UpdatePlaybackTargetUi();
    }

    private void UpdateSavedProfilesSummary()
    {
        int count = _appSettings.DeviceProfiles.Count;
        string folderText = string.IsNullOrWhiteSpace(_appSettings.LastVideoFolder)
            ? "No saved folder"
            : _appSettings.LastVideoFolder;
        SavedProfilesSummary.Text = $"{count} device calibration profile(s) saved  •  Folder: {folderText}";
    }

    private void LoopbackSourceComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_isLoadingSettingsUi || LoopbackSourceComboBox.SelectedItem is not ComboBoxItem item)
        {
            return;
        }

        _appSettings.LoopbackDeviceId = item.Tag as string ?? string.Empty;
        _settingsService.Save(_appSettings);
    }

    private void BufferLatencyComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_isLoadingSettingsUi || BufferLatencyComboBox.SelectedItem is not ComboBoxItem item)
        {
            return;
        }

        if (item.Tag is string tag && int.TryParse(tag, out int latency))
        {
            _appSettings.BufferLatencyMs = latency;
            _audioSyncEngine.BufferLatencyMs = latency;
            _settingsService.Save(_appSettings);
        }
    }

    private async void SyncPulseButton_Click(object sender, RoutedEventArgs e)
    {
        if (_syncPulseService.IsPlaying)
        {
            _syncPulseService.Stop();
            return;
        }

        try
        {
            if (!_audioSyncEngine.IsStreaming)
            {
                await StartSharingAsync(silentIfSingleDefault: true);
            }

            string? captureId = string.IsNullOrWhiteSpace(_appSettings.LoopbackDeviceId)
                ? null
                : _appSettings.LoopbackDeviceId;
            _syncPulseService.Start(captureId);
        }
        catch (Exception ex)
        {
            MessageBox.Show(
                this,
                $"Unable to start sync calibration pulse: {ex.Message}",
                "PlusOne",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
        }
    }

    private void SyncPulseService_PlayingStateChanged(object? sender, bool isPlaying)
    {
        Dispatcher.BeginInvoke(() =>
        {
            SyncPulseLabel.Text = isPlaying ? "Stop Sync Pulse" : "Play Sync Pulse";
            SyncPulseIcon.Data = Geometry.Parse(isPlaying ? "M6,6 H18 V18 H6 Z" : "M8,5 V19 L19,12 Z");
            SyncPulseButton.Background = isPlaying
                ? new SolidColorBrush(Color.FromRgb(0x05, 0x96, 0x69))
                : (Brush)FindResource("PrimaryDarkBrush");
        });
    }

    private void ResetAllSyncButton_Click(object sender, RoutedEventArgs e)
    {
        foreach (AudioDeviceItem device in _managedDevices)
        {
            device.SyncOffsetMs = 0;
        }

        foreach (DeviceCalibrationProfile profile in _appSettings.DeviceProfiles.Values)
        {
            profile.SyncOffsetMs = 0;
        }

        _settingsService.Save(_appSettings);
        UpdateSavedProfilesSummary();
    }

    private void ClearSavedFolderButton_Click(object sender, RoutedEventArgs e)
    {
        _selectedFolderPath = string.Empty;
        _appSettings.LastVideoFolder = string.Empty;
        _settingsService.Save(_appSettings);

        _mediaPlayer?.Stop();
        if (_audioSyncEngine.IsDirectPcmMode)
        {
            _ = _audioSyncEngine.StopAsync();
        }

        InlinePlayerPanel.Visibility = Visibility.Collapsed;
        FolderPathBarGrid.Visibility = Visibility.Visible;
        if (_isTheaterMode)
        {
            SetTheaterMode(false);
        }

        SelectedFolderText.Text = "No folder selected";
        SelectedFolderText.Foreground = (Brush)FindResource("TextSecondaryBrush");
        VideoFilesItemsControl.ItemsSource = null;
        VideoLibraryPanel.Visibility = Visibility.Collapsed;
        EmptyFolderPrompt.Visibility = Visibility.Visible;
        FolderPromptTitle.Text = "Select Folder";
        FolderPromptSubtitle.Text = "Choose a folder containing your video files";

        UpdateSavedProfilesSummary();
    }

    private void CopySupportEmail_Click(object sender, RoutedEventArgs e)
    {
        Clipboard.SetText("o210250@rguktong.ac.in");
        MessageBox.Show(
            this,
            "Support email copied to clipboard: o210250@rguktong.ac.in",
            "PlusOne",
            MessageBoxButton.OK,
            MessageBoxImage.Information);
    }

    private void OpenGitHubRepo_Click(object sender, RoutedEventArgs e)
    {
        Process.Start(new ProcessStartInfo("https://github.com/Mayif0250/PlusOne")
        {
            UseShellExecute = true
        });
    }
}
