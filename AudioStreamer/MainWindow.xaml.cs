using Application = System.Windows.Application;
using Button = System.Windows.Controls.Button;
using MessageBox = System.Windows.MessageBox;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Windows.Interop;
using AudioStreamer.Models;
using AudioStreamer.Services;

namespace AudioStreamer;

public partial class MainWindow : Window
{
    private readonly PlaybackDeviceCatalog deviceCatalog = new();
    private readonly ObservableCollection<PlaybackDeviceInfo> allDevices = [];
    private readonly ObservableCollection<PlaybackDeviceInfo> availableOutputDevices = [];
    private readonly ObservableCollection<OutputRouteSelection> outputRoutes = [];
    private readonly DispatcherTimer captureUiTimer = new() { Interval = TimeSpan.FromMilliseconds(250) };
    private SystemLoopbackCaptureService? captureService;
    private System.Windows.Forms.NotifyIcon? trayIcon;
    private System.Drawing.Icon? applicationIcon;
    private bool isRefreshing, isUpdatingSourceSelection, isStoppingCapture;

    public ObservableCollection<PlaybackDeviceInfo> AvailableOutputDevices => availableOutputDevices;

    public MainWindow()
    {
        InitializeComponent();
        SourceDeviceComboBox.ItemsSource = allDevices;
        OutputRoutesList.ItemsSource = outputRoutes;
        captureUiTimer.Tick += CaptureUiTimer_Tick;
        ApplyTheme(false);
        InitializeTrayIcon();
        Closed += MainWindow_Closed;
    }

    private void InitializeTrayIcon()
    {
        applicationIcon = CreateApplicationIcon();
        Icon = Imaging.CreateBitmapSourceFromHIcon(
            applicationIcon.Handle, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
        Icon.Freeze();

        var menu = new System.Windows.Forms.ContextMenuStrip();
        var openItem = new System.Windows.Forms.ToolStripMenuItem("Open Audio Routing");
        openItem.Click += (_, _) => RestoreFromTray();
        var exitItem = new System.Windows.Forms.ToolStripMenuItem("Exit");
        exitItem.Click += (_, _) => Dispatcher.Invoke(Close);
        menu.Items.Add(openItem);
        menu.Items.Add(new System.Windows.Forms.ToolStripSeparator());
        menu.Items.Add(exitItem);

        trayIcon = new System.Windows.Forms.NotifyIcon
        {
            Icon = applicationIcon,
            Text = "Audio Routing",
            ContextMenuStrip = menu,
            Visible = true
        };
        trayIcon.DoubleClick += (_, _) => RestoreFromTray();
    }

    private void RestoreFromTray()
    {
        Dispatcher.Invoke(() =>
        {
            if (!IsVisible) Show();
            if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
            Activate();
        });
    }

    private void MainWindow_Closed(object? sender, EventArgs e)
    {
        if (trayIcon is not null)
        {
            trayIcon.Visible = false;
            trayIcon.Dispose();
            trayIcon = null;
        }
        applicationIcon?.Dispose();
        applicationIcon = null;
    }

    private static System.Drawing.Icon CreateApplicationIcon()
    {
        using var bitmap = new System.Drawing.Bitmap(32, 32, PixelFormat.Format32bppArgb);
        using (var graphics = System.Drawing.Graphics.FromImage(bitmap))
        {
            graphics.SmoothingMode = SmoothingMode.AntiAlias;
            graphics.Clear(System.Drawing.Color.Transparent);

            using var background = new System.Drawing.SolidBrush(
                System.Drawing.Color.FromArgb(139, 124, 255));
            using var roundedRectangle = new GraphicsPath();
            roundedRectangle.AddArc(1, 1, 12, 12, 180, 90);
            roundedRectangle.AddArc(19, 1, 12, 12, 270, 90);
            roundedRectangle.AddArc(19, 19, 12, 12, 0, 90);
            roundedRectangle.AddArc(1, 19, 12, 12, 90, 90);
            roundedRectangle.CloseFigure();
            graphics.FillPath(background, roundedRectangle);

            using var lightning = new System.Drawing.SolidBrush(System.Drawing.Color.White);
            graphics.FillPolygon(lightning,
            [
                new System.Drawing.Point(17, 4),
                new System.Drawing.Point(9, 17),
                new System.Drawing.Point(14, 17),
                new System.Drawing.Point(12, 28),
                new System.Drawing.Point(24, 13),
                new System.Drawing.Point(18, 13),
                new System.Drawing.Point(21, 4)
            ]);
        }

        var handle = bitmap.GetHicon();
        try
        {
            var borrowedIcon = System.Drawing.Icon.FromHandle(handle);
            return (System.Drawing.Icon)borrowedIcon.Clone();
        }
        finally
        {
            DestroyIcon(handle);
        }
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool DestroyIcon(IntPtr handle);

    private async void MainWindow_Loaded(object sender, RoutedEventArgs e) => await RefreshDevicesAsync();

    private void MinimizeWindowButton_Click(object sender, RoutedEventArgs e) =>
        WindowState = WindowState.Minimized;

    private void MaximizeRestoreWindowButton_Click(object sender, RoutedEventArgs e) =>
        WindowState = WindowState == WindowState.Maximized
            ? WindowState.Normal
            : WindowState.Maximized;

    private void CloseWindowButton_Click(object sender, RoutedEventArgs e) => Close();

    private void MainWindow_StateChanged(object? sender, EventArgs e) =>
        MaximizeRestoreButton.Content = WindowState == WindowState.Maximized ? "\uE923" : "\uE922";
    private void LightThemeButton_Click(object sender, RoutedEventArgs e) => ApplyTheme(true);
    private void DarkThemeButton_Click(object sender, RoutedEventArgs e) => ApplyTheme(false);

    private void ApplyTheme(bool light)
    {
        var palette = light
            ? new Dictionary<string, string>
            {
                ["WindowBackgroundBrush"]="#F4F5F7", ["PanelBackgroundBrush"]="#FFFFFF", ["PanelBorderBrush"]="#E0E3E8",
                ["PrimaryTextBrush"]="#17181C", ["SecondaryTextBrush"]="#6B707A", ["AccentBrush"]="#6957E8",
                ["InputBackgroundBrush"]="#F8F9FB", ["InputBorderBrush"]="#D7DBE2", ["RowBackgroundBrush"]="#F8F9FB",
                ["TrackBackgroundBrush"]="#E3E6EC", ["ButtonBackgroundBrush"]="#F0F1F4", ["ButtonBorderBrush"]="#D8DCE3", ["HoverBrush"]="#E8EAF0"
            }
            : new Dictionary<string, string>
            {
                ["WindowBackgroundBrush"]="#000000", ["PanelBackgroundBrush"]="#09090B", ["PanelBorderBrush"]="#252529",
                ["PrimaryTextBrush"]="#F5F5F7", ["SecondaryTextBrush"]="#A1A1AA", ["AccentBrush"]="#8B7CFF",
                ["InputBackgroundBrush"]="#111114", ["InputBorderBrush"]="#303036", ["RowBackgroundBrush"]="#101013",
                ["TrackBackgroundBrush"]="#303036", ["ButtonBackgroundBrush"]="#17171B", ["ButtonBorderBrush"]="#303036", ["HoverBrush"]="#202026"
            };
        foreach (var pair in palette)
            Application.Current.Resources[pair.Key] = new System.Windows.Media.SolidColorBrush(
                (System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString(pair.Value));
        var accent = (System.Windows.Media.Brush)Application.Current.Resources["AccentBrush"];
        var neutral = (System.Windows.Media.Brush)Application.Current.Resources["ButtonBackgroundBrush"];
        var foreground = (System.Windows.Media.Brush)Application.Current.Resources["PrimaryTextBrush"];
        var border = (System.Windows.Media.Brush)Application.Current.Resources["ButtonBorderBrush"];
        LightThemeButton.Background = light ? accent : neutral;
        LightThemeButton.Foreground = light ? System.Windows.Media.Brushes.White : foreground;
        DarkThemeButton.Background = light ? neutral : accent;
        DarkThemeButton.Foreground = light ? foreground : System.Windows.Media.Brushes.White;
        LightThemeButton.BorderBrush = border;
        DarkThemeButton.BorderBrush = border;
    }
    private async void RefreshDevicesButton_Click(object sender, RoutedEventArgs e) => await RefreshDevicesAsync();
    private void AddOutputRouteButton_Click(object sender, RoutedEventArgs e) => AddOutputRoute();

    private void RemoveOutputRouteButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: OutputRouteSelection route })
        {
            route.PropertyChanged -= OutputRoute_PropertyChanged;
            outputRoutes.Remove(route);
        }
        UpdateOutputSummary();
    }

    private void ToggleMuteButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: OutputRouteSelection route })
            route.IsMuted = !route.IsMuted;
    }

    private async void ToggleCaptureButton_Click(object sender, RoutedEventArgs e)
    {
        if (captureService is not null) { await StopCaptureAsync(); return; }
        if (SourceDeviceComboBox.SelectedItem is not PlaybackDeviceInfo source)
        {
            ShowValidationMessage("Select a source device first.");
            return;
        }

        var selectedRoutes = outputRoutes.Where(route => route.SelectedDevice is not null).ToList();
        var selectedOutputs = selectedRoutes.Select(route => route.SelectedDevice!).ToList();
        if (selectedOutputs.Count == 0)
        {
            ShowValidationMessage("Add at least one output device and select it.");
            return;
        }
        var duplicate = selectedOutputs.GroupBy(device => device.Id, StringComparer.OrdinalIgnoreCase)
            .FirstOrDefault(group => group.Count() > 1);
        if (duplicate is not null)
        {
            ShowValidationMessage($"The output device “{duplicate.First().Name}” is selected more than once.");
            return;
        }
        if (selectedOutputs.Any(device => string.Equals(device.Id, source.Id, StringComparison.OrdinalIgnoreCase)))
        {
            ShowValidationMessage("The source device cannot also be selected as an output.");
            return;
        }

        var settings = selectedRoutes.ToDictionary(
            route => route.SelectedDevice!.Id,
            route => new SystemLoopbackCaptureService.OutputSettings(route.VolumePercent, route.IsMuted),
            StringComparer.OrdinalIgnoreCase);

        ToggleCaptureButton.IsEnabled = false;
        CaptureStatusText.Text = "Starting audio stream...";
        var service = new SystemLoopbackCaptureService();
        SetConfigurationEnabled(false);
        try
        {
            await service.StartAsync(source.Id, selectedOutputs.Select(device => device.Id).ToArray(), settings);
            captureService = service;
            ToggleCaptureButton.Content = "Stop streaming";
            CaptureStatusText.Text = $"Streaming from {source.Name} to {selectedOutputs.Count} output device(s) — {service.FormatDescription}";
            captureUiTimer.Start();
        }
        catch (Exception exception)
        {
            await service.DisposeAsync();
            SetConfigurationEnabled(true);
            CaptureStatusText.Text = "Audio stream could not be started.";
            MessageBox.Show(this,
                $"WASAPI capture or one of the output devices could not be started. No stream was left running.\n\n{exception.Message}",
                "Audio routing", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally { ToggleCaptureButton.IsEnabled = true; }
    }

    private async void CaptureUiTimer_Tick(object? sender, EventArgs e)
    {
        if (captureService is null) return;
        if (captureService.LastError is not null)
        {
            var message = captureService.LastError.Message;
            await StopCaptureAsync();
            CaptureStatusText.Text = $"Capture stopped: {message}";
            return;
        }
        var statuses = captureService.OutputStatuses;
        var activeCount = statuses.Count(status => status.IsRunning);
        if (activeCount == 0)
        {
            await StopCaptureAsync();
            CaptureStatusText.Text = "All output devices have stopped.";
            return;
        }
        var summary = string.Join(" · ", statuses.Select(status => status.IsRunning
            ? $"{status.DeviceName}: {status.BufferedMilliseconds:N0} ms queued / {status.PlaybackLatencyMilliseconds} ms output"
            : $"{status.DeviceName}: unavailable{(string.IsNullOrWhiteSpace(status.Error) ? "" : $" ({status.Error})")}"));
        CaptureStatusText.Text = $"Streaming — {activeCount}/{statuses.Count} outputs active — {summary}";
    }

    private async Task StopCaptureAsync()
    {
        if (isStoppingCapture) return;
        isStoppingCapture = true;
        captureUiTimer.Stop();
        ToggleCaptureButton.IsEnabled = false;
        var service = captureService;
        captureService = null;
        try { if (service is not null) await service.DisposeAsync(); }
        finally
        {
            SetConfigurationEnabled(true);
            ToggleCaptureButton.Content = "Start streaming";
            ToggleCaptureButton.IsEnabled = true;
            isStoppingCapture = false;
        }
    }

    private async Task RefreshDevicesAsync()
    {
        if (isRefreshing || captureService is not null) return;
        isRefreshing = true;
        RefreshDevicesButton.IsEnabled = false;
        DeviceStatusText.Text = "Finding devices...";
        var previousSourceId = (SourceDeviceComboBox.SelectedItem as PlaybackDeviceInfo)?.Id;
        var previousSelections = outputRoutes.Select(route => route.SelectedDevice?.Id).ToArray();
        try
        {
            var discovered = await Task.Run(deviceCatalog.GetPlaybackDevices);
            allDevices.Clear();
            foreach (var device in discovered) allDevices.Add(device);
            isUpdatingSourceSelection = true;
            SourceDeviceComboBox.SelectedItem = allDevices.FirstOrDefault(device =>
                string.Equals(device.Id, previousSourceId, StringComparison.OrdinalIgnoreCase))
                ?? allDevices.FirstOrDefault(device => device.IsDefault) ?? allDevices.FirstOrDefault();
            isUpdatingSourceSelection = false;
            availableOutputDevices.Clear();
            RebuildAvailableOutputDevices();
            for (var i = 0; i < outputRoutes.Count; i++)
            {
                var id = i < previousSelections.Length ? previousSelections[i] : null;
                outputRoutes[i].SelectedDevice = availableOutputDevices.FirstOrDefault(device =>
                    string.Equals(device.Id, id, StringComparison.OrdinalIgnoreCase));
            }
            if (outputRoutes.Count == 0) AddOutputRoute();
            UpdateDeviceStatus();
            UpdateOutputSummary();
        }
        catch (Exception exception)
        {
            allDevices.Clear();
            availableOutputDevices.Clear();
            SourceDeviceComboBox.SelectedItem = null;
            DeviceStatusText.Text = "Could not enumerate playback devices.";
            MessageBox.Show(this, $"Windows audio device discovery failed.\n\n{exception.Message}",
                "Audio device discovery", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            isUpdatingSourceSelection = false;
            RefreshDevicesButton.IsEnabled = true;
            isRefreshing = false;
        }
    }

    private void SourceDeviceComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (isUpdatingSourceSelection) return;
        RebuildAvailableOutputDevices();
        foreach (var route in outputRoutes)
            if (route.SelectedDevice is not null &&
                !availableOutputDevices.Any(device => string.Equals(device.Id, route.SelectedDevice.Id, StringComparison.OrdinalIgnoreCase)))
                route.SelectedDevice = null;
        UpdateDeviceStatus();
        UpdateOutputSummary();
    }

    private void OutputDeviceComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e) => UpdateOutputSummary();

    private void AddOutputRoute()
    {
        var route = new OutputRouteSelection();
        route.PropertyChanged += OutputRoute_PropertyChanged;
        outputRoutes.Add(route);
        UpdateOutputSummary();
    }

    private void OutputRoute_PropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (sender is not OutputRouteSelection route || route.SelectedDevice is null || captureService is null)
            return;

        if (e.PropertyName == nameof(OutputRouteSelection.VolumePercent))
            captureService.SetOutputVolume(route.SelectedDevice.Id, route.VolumePercent);
        else if (e.PropertyName == nameof(OutputRouteSelection.IsMuted))
            captureService.SetOutputMuted(route.SelectedDevice.Id, route.IsMuted);
    }

    private void RebuildAvailableOutputDevices()
    {
        var sourceId = (SourceDeviceComboBox.SelectedItem as PlaybackDeviceInfo)?.Id;
        var allowedDevices = allDevices
            .Where(device => !string.Equals(device.Id, sourceId, StringComparison.OrdinalIgnoreCase))
            .ToList();

        foreach (var existing in availableOutputDevices.ToArray())
            if (!allowedDevices.Any(device => string.Equals(device.Id, existing.Id, StringComparison.OrdinalIgnoreCase)))
                availableOutputDevices.Remove(existing);

        foreach (var device in allowedDevices)
            if (!availableOutputDevices.Any(existing => string.Equals(existing.Id, device.Id, StringComparison.OrdinalIgnoreCase)))
                availableOutputDevices.Add(device);
    }

    private void UpdateDeviceStatus() => DeviceStatusText.Text = allDevices.Count switch
    {
        0 => "No playback devices",
        1 => "1 playback device",
        _ => $"{allDevices.Count} playback devices"
    };

    private void UpdateOutputSummary()
    {
        var count = outputRoutes.Count(route => route.SelectedDevice is not null);
        OutputSummaryText.Text = count == 0 ? "No output devices selected." : $"{count} output device(s) selected.";
    }

    private void SetConfigurationEnabled(bool enabled)
    {
        SourceDeviceComboBox.IsEnabled = enabled;
        AddOutputRouteButton.IsEnabled = enabled;
        RefreshDevicesButton.IsEnabled = enabled;
        foreach (var route in outputRoutes)
            route.IsDeviceSelectionEnabled = enabled;
    }

    private void ShowValidationMessage(string message) =>
        MessageBox.Show(this, message, "Audio routing", MessageBoxButton.OK, MessageBoxImage.Information);
}