using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using Microsoft.Win32;
using PlusOne.Models;
using PlusOne.Services;

namespace PlusOne;

/// <summary>
/// Interaction logic for MainWindow.xaml
/// </summary>
public partial class MainWindow : Window
{
    private const double IslandCollapsedWidth = 244;
    private const double IslandExpandedWidth = 412;
    private const double IslandCollapsedHeight = 40;
    private const double IslandExpandedHeight = 48;

    private readonly TextBlock[] _deviceNameLabels;
    private readonly AudioDeviceItem?[] _pairedSlots = new AudioDeviceItem?[4];
    private readonly ObservableCollection<AudioDeviceItem> _managedDevices = [];
    private readonly DispatcherTimer _islandCollapseTimer;
    private readonly IAudioDeviceService _audioDeviceService;
    private readonly IAudioSyncEngine _audioSyncEngine;
    private readonly IMediaLibraryService _mediaLibraryService;
    private IReadOnlyList<AudioDeviceItem> _availableDevices = [];
    private string _selectedFolderPath = string.Empty;
    private UniformGrid? _deviceCardsUniformGrid;
    private bool _isIslandExpanded;
    private bool _isTogglingStream;

    public MainWindow()
    {
        InitializeComponent();
        ApplyScreenSizing();
        _deviceNameLabels = [DeviceName0, DeviceName1, DeviceName2, DeviceName3];
        DeviceCardsItemsControl.ItemsSource = _managedDevices;

        _audioDeviceService = new AudioDeviceService();
        _audioSyncEngine = new AudioSyncEngine();
        _mediaLibraryService = new MediaLibraryService();

        _audioDeviceService.DevicesChanged += AudioDeviceService_DevicesChanged;
        _audioSyncEngine.StreamingStateChanged += AudioSyncEngine_StreamingStateChanged;
        _audioSyncEngine.EngineError += AudioSyncEngine_EngineError;

        RefreshAudioDevices(autoPopulateManaged: true);

        _islandCollapseTimer = new DispatcherTimer
        {
            Interval = TimeSpan.FromMilliseconds(180)
        };
        _islandCollapseTimer.Tick += (_, _) =>
        {
            _islandCollapseTimer.Stop();
            SetIslandExpanded(false);
        };

        Loaded += (_, _) => AnimatePageEntrance(HomeViewGrid, HomeViewTransform);
        Closed += (_, _) =>
        {
            _audioDeviceService.DevicesChanged -= AudioDeviceService_DevicesChanged;
            _audioSyncEngine.StreamingStateChanged -= AudioSyncEngine_StreamingStateChanged;
            _audioSyncEngine.EngineError -= AudioSyncEngine_EngineError;

            foreach (AudioDeviceItem device in _managedDevices)
            {
                device.PropertyChanged -= ManagedDevice_PropertyChanged;
            }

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

    private void SetIslandExpanded(bool expanded)
    {
        if (_isIslandExpanded == expanded)
        {
            return;
        }

        _isIslandExpanded = expanded;

        var morphDuration = TimeSpan.FromMilliseconds(expanded ? 280 : 220);
        IEasingFunction ease = expanded
            ? new BackEase { EasingMode = EasingMode.EaseOut, Amplitude = 0.22 }
            : new CubicEase { EasingMode = EasingMode.EaseOut };

        var widthAnim = new DoubleAnimation(expanded ? IslandExpandedWidth : IslandCollapsedWidth, morphDuration)
        {
            EasingFunction = ease
        };
        var heightAnim = new DoubleAnimation(expanded ? IslandExpandedHeight : IslandCollapsedHeight, morphDuration)
        {
            EasingFunction = ease
        };

        DynamicIslandBorder.BeginAnimation(WidthProperty, widthAnim);
        DynamicIslandBorder.BeginAnimation(HeightProperty, heightAnim);
        DynamicIslandBorder.CornerRadius = new CornerRadius(expanded ? IslandExpandedHeight / 2 : IslandCollapsedHeight / 2);

        UIElement incoming = expanded ? IslandExpandedView : IslandCompactView;
        UIElement outgoing = expanded ? IslandCompactView : IslandExpandedView;

        outgoing.Visibility = Visibility.Collapsed;
        outgoing.BeginAnimation(OpacityProperty, null);
        outgoing.Opacity = 0;

        incoming.Visibility = Visibility.Visible;
        incoming.Opacity = 0;
        incoming.BeginAnimation(OpacityProperty, new DoubleAnimation(1, TimeSpan.FromMilliseconds(180)));
    }

    private void NavTab_Checked(object sender, RoutedEventArgs e)
    {
        if (IslandActiveLabel is null || IslandActiveIcon is null || sender is not RadioButton { Tag: string tabName })
        {
            return;
        }

        IslandActiveLabel.Text = tabName;

        string geometryKey = tabName switch
        {
            "Device Manager" => "GearIconGeometry",
            "Contact Us" => "ContactIconGeometry",
            _ => "HomeIconGeometry"
        };

        IslandActiveIcon.Data = (Geometry)FindResource(geometryKey);

        if (HomeViewGrid is null || DeviceManagerViewBorder is null)
        {
            return;
        }

        bool showDeviceManager = tabName == "Device Manager";
        if (showDeviceManager)
        {
            bool wasCollapsed = DeviceManagerViewBorder.Visibility != Visibility.Visible;
            HomeViewGrid.Visibility = Visibility.Collapsed;
            DeviceManagerViewBorder.Visibility = Visibility.Visible;
            if (wasCollapsed)
            {
                AnimatePageEntrance(DeviceManagerViewBorder, DeviceManagerTransform);
            }
        }
        else
        {
            bool wasCollapsed = HomeViewGrid.Visibility != Visibility.Visible;
            DeviceManagerViewBorder.Visibility = Visibility.Collapsed;
            HomeViewGrid.Visibility = Visibility.Visible;
            if (wasCollapsed)
            {
                AnimatePageEntrance(HomeViewGrid, HomeViewTransform);
            }
        }
    }

    private static void AnimatePageEntrance(UIElement page, TranslateTransform transform)
    {
        var duration = TimeSpan.FromMilliseconds(220);
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };

        page.BeginAnimation(OpacityProperty, null);
        page.Opacity = 0;

        transform.BeginAnimation(TranslateTransform.YProperty, null);
        transform.Y = 6;

        page.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, duration)
        {
            EasingFunction = ease
        });
        transform.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(6, 0, duration)
        {
            EasingFunction = ease
        });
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
        if (sender is not AudioDeviceItem device || !_audioSyncEngine.IsStreaming)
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
            LoadVideoFolder(dialog.FolderName);
        }
    }

    private void RescanFolderButton_Click(object sender, RoutedEventArgs e)
    {
        if (!string.IsNullOrWhiteSpace(_selectedFolderPath))
        {
            LoadVideoFolder(_selectedFolderPath);
        }
    }

    private void LoadVideoFolder(string folderPath)
    {
        _selectedFolderPath = folderPath;
        SelectedFolderText.Text = folderPath;
        SelectedFolderText.Foreground = (Brush)FindResource("TextPrimaryBrush");

        IReadOnlyList<VideoFileItem> videos = _mediaLibraryService.GetVideosInFolder(folderPath);
        VideoFilesItemsControl.ItemsSource = videos;

        if (videos.Count > 0)
        {
            EmptyFolderPrompt.Visibility = Visibility.Collapsed;
            VideoLibraryPanel.Visibility = Visibility.Visible;
            VideoCountText.Text = videos.Count == 1 ? "1 video" : $"{videos.Count} videos";
        }
        else
        {
            VideoLibraryPanel.Visibility = Visibility.Collapsed;
            EmptyFolderPrompt.Visibility = Visibility.Visible;
            FolderPromptTitle.Text = "No Videos Found";
            FolderPromptSubtitle.Text = "This folder does not contain any supported video files (.mp4, .mkv, .avi, .mov, .webm)";
        }
    }

    private async void WatchVideoButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: VideoFileItem video })
        {
            return;
        }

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
                $"Unable to open video: {ex.Message}",
                "PlusOne",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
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

        AudioDeviceItem? defaultCapture = _audioDeviceService.GetDefaultOutputDevice();
        bool hasSecondaryTarget = targets.Any(
            t => defaultCapture is null || !string.Equals(t.DeviceId, defaultCapture.DeviceId, StringComparison.OrdinalIgnoreCase));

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

        await _audioSyncEngine.StartAsync(targets, defaultCapture?.DeviceId);
    }

    private void MoreOptionsButton_Click(object sender, RoutedEventArgs e)
    {
        if (MoreOptionsButton.ContextMenu is null)
        {
            return;
        }

        MoreOptionsButton.ContextMenu.PlacementTarget = MoreOptionsButton;
        MoreOptionsButton.ContextMenu.Placement = PlacementMode.Bottom;
        MoreOptionsButton.ContextMenu.IsOpen = true;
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

        pickerMenu.PlacementTarget = slotButton;
        pickerMenu.Placement = PlacementMode.Bottom;
        pickerMenu.IsOpen = true;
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

        menu.PlacementTarget = ManageDevicesButton;
        menu.Placement = PlacementMode.Bottom;
        menu.IsOpen = true;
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
            device.IsMuted = !device.IsMuted;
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
        MessageBox.Show(
            this,
            "Audio sync & application settings will appear here.",
            "Settings",
            MessageBoxButton.OK,
            MessageBoxImage.Information);
    }
}
