using System;
using System.Collections.ObjectModel;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using Microsoft.Win32;
using PlusOne.Models;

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
    private readonly ObservableCollection<AudioDeviceItem> _managedDevices = [];
    private readonly DispatcherTimer _islandCollapseTimer;
    private UniformGrid? _deviceCardsUniformGrid;
    private bool _isIslandExpanded;

    public MainWindow()
    {
        InitializeComponent();
        ApplyScreenSizing();
        _deviceNameLabels = [DeviceName0, DeviceName1, DeviceName2, DeviceName3];

        _managedDevices.Add(new AudioDeviceItem("Name", "Wired / Wireless", 68));
        DeviceCardsItemsControl.ItemsSource = _managedDevices;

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

    private void UpdateIslandStatus()
    {
        int connectedCount = _deviceNameLabels.Count(label => label.Text != "Name");
        IslandStatusText.Text = $"{connectedCount} paired";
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
            SelectedFolderText.Text = dialog.FolderName;
            SelectedFolderText.Foreground = (Brush)FindResource("TextPrimaryBrush");
        }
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
        if (sender is not Button { Tag: string tagText } || !int.TryParse(tagText, out int slotIndex))
        {
            return;
        }

        if (slotIndex < 0 || slotIndex >= _deviceNameLabels.Length)
        {
            return;
        }

        TextBlock label = _deviceNameLabels[slotIndex];
        if (label.Text == "Name")
        {
            label.Text = $"Device {slotIndex + 1}";
            label.Foreground = (Brush)FindResource("TextPrimaryBrush");
            label.FontWeight = FontWeights.SemiBold;
        }
        else
        {
            label.Text = "Name";
            label.Foreground = (Brush)FindResource("TextSlotMutedBrush");
            label.FontWeight = FontWeights.Normal;
        }

        UpdateIslandStatus();
    }

    private void ScanDevicesMenuItem_Click(object sender, RoutedEventArgs e)
    {
        MessageBox.Show(
            this,
            "Scanning for nearby Bluetooth audio devices...",
            "PlusOne",
            MessageBoxButton.OK,
            MessageBoxImage.Information);
    }

    private void ClearDevicesMenuItem_Click(object sender, RoutedEventArgs e)
    {
        var mutedBrush = (Brush)FindResource("TextSlotMutedBrush");
        foreach (TextBlock label in _deviceNameLabels)
        {
            label.Text = "Name";
            label.Foreground = mutedBrush;
            label.FontWeight = FontWeights.Normal;
        }

        UpdateIslandStatus();
    }

    private void ManageDevicesButton_Click(object sender, RoutedEventArgs e)
    {
        int nextIndex = _managedDevices.Count + 1;
        string name = nextIndex == 1 ? "Name" : $"Device {nextIndex}";
        _managedDevices.Add(new AudioDeviceItem(name, "Wired / Wireless", 68));
    }

    private void RemoveDeviceCard_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: AudioDeviceItem device })
        {
            _managedDevices.Remove(device);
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
