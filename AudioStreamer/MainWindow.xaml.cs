using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using AudioStreamer.Models;
using AudioStreamer.Services;

namespace AudioStreamer;

public partial class MainWindow : Window
{
    private readonly PlaybackDeviceCatalog deviceCatalog = new();
    private readonly ObservableCollection<PlaybackDeviceInfo> allDevices = [];
    private readonly ObservableCollection<PlaybackDeviceInfo> outputDevices = [];
    private readonly DispatcherTimer captureUiTimer = new() { Interval = TimeSpan.FromMilliseconds(250) };
    private SystemLoopbackCaptureService? captureService;
    private bool isRefreshing;
    private bool isUpdatingSourceSelection;
    private bool isStoppingCapture;

    public MainWindow()
    {
        InitializeComponent();
        SourceDeviceComboBox.ItemsSource = allDevices;
        OutputDevicesList.ItemsSource = outputDevices;
        captureUiTimer.Tick += CaptureUiTimer_Tick;
    }

    private async void MainWindow_Loaded(object sender, RoutedEventArgs e) =>
        await RefreshDevicesAsync();

    private async void RefreshDevicesButton_Click(object sender, RoutedEventArgs e) =>
        await RefreshDevicesAsync();

    private async void ToggleCaptureButton_Click(object sender, RoutedEventArgs e)
    {
        if (captureService is not null)
        {
            await StopCaptureAsync();
            return;
        }

        if (SourceDeviceComboBox.SelectedItem is not PlaybackDeviceInfo source)
        {
            MessageBox.Show(this, "Select a source playback device first.",
                "System-wide streaming", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        var selectedOutputs = outputDevices.Where(device => device.IsSelected).ToList();
        if (selectedOutputs.Count != 1)
        {
            MessageBox.Show(this, "Select exactly one output device for this streaming test.",
                "System-wide streaming", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        var output = selectedOutputs[0];
        ToggleCaptureButton.IsEnabled = false;
        CaptureStatusText.Text = "Starting audio stream...";

        var service = new SystemLoopbackCaptureService();
        try
        {
            await service.StartAsync(source.Id, output.Id);
            captureService = service;

            SourceDeviceComboBox.IsEnabled = false;
            OutputDevicesList.IsEnabled = false;
            RefreshDevicesButton.IsEnabled = false;
            ToggleCaptureButton.Content = "Stop streaming";
            CaptureStatusText.Text = $"Streaming {source.Name} → {output.Name} — {service.FormatDescription}";
            captureUiTimer.Start();
        }
        catch (Exception exception)
        {
            await service.DisposeAsync();
            CaptureStatusText.Text = "Audio stream could not be started.";
            MessageBox.Show(this,
                $"WASAPI capture or playback could not be started.\n\n{exception.Message}",
                "System-wide streaming", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            ToggleCaptureButton.IsEnabled = true;
        }
    }

    private async void CaptureUiTimer_Tick(object? sender, EventArgs e)
    {
        if (captureService is null) return;

        if (captureService.LastError is not null)
        {
            var message = captureService.LastError.Message;
            await StopCaptureAsync();
            CaptureStatusText.Text = $"Streaming stopped: {message}";
            return;
        }

        if (!captureService.IsRunning)
        {
            await StopCaptureAsync();
            CaptureStatusText.Text = "Streaming stopped.";
            return;
        }

        var receivedKb = captureService.CapturedBytes / 1024d;
        var consumedKb = captureService.PlayedBytes / 1024d;
        var latencyMode = captureService.IsLowLatencyActive ? "IAudioClient3 low-latency" : "standard shared mode";
        CaptureStatusText.Text =
            $"Streaming — {captureService.FormatDescription} — received {receivedKb:N0} KB / consumed {consumedKb:N0} KB — " +
            $"queued {captureService.BufferedMilliseconds:N0} ms / output {captureService.PlaybackLatencyMilliseconds} ms — {latencyMode}";
    }

    private async Task StopCaptureAsync()
    {
        if (isStoppingCapture) return;
        isStoppingCapture = true;
        captureUiTimer.Stop();
        ToggleCaptureButton.IsEnabled = false;

        var service = captureService;
        captureService = null;

        try
        {
            if (service is not null)
                await service.DisposeAsync();
        }
        finally
        {
            SourceDeviceComboBox.IsEnabled = true;
            OutputDevicesList.IsEnabled = true;
            RefreshDevicesButton.IsEnabled = true;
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
        DeviceStatusText.Text = "Looking for playback devices...";

        var previousSourceId = (SourceDeviceComboBox.SelectedItem as PlaybackDeviceInfo)?.Id;
        var selectedOutputIds = outputDevices.Where(d => d.IsSelected)
            .Select(d => d.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);

        try
        {
            var discovered = await Task.Run(deviceCatalog.GetPlaybackDevices);

            allDevices.Clear();
            foreach (var device in discovered)
            {
                device.IsSelected = selectedOutputIds.Contains(device.Id);
                allDevices.Add(device);
            }

            var source = allDevices.FirstOrDefault(d =>
                string.Equals(d.Id, previousSourceId, StringComparison.OrdinalIgnoreCase))
                ?? allDevices.FirstOrDefault(d => d.IsDefault)
                ?? allDevices.FirstOrDefault();

            isUpdatingSourceSelection = true;
            SourceDeviceComboBox.SelectedItem = source;
            isUpdatingSourceSelection = false;

            RebuildOutputDeviceList();
            UpdateDeviceStatus();
        }
        catch (Exception exception)
        {
            allDevices.Clear();
            outputDevices.Clear();
            SourceDeviceComboBox.SelectedItem = null;
            OutputEmptyText.Visibility = Visibility.Visible;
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

        RebuildOutputDeviceList();
        UpdateDeviceStatus();
    }

    private void OutputDeviceCheckBox_Checked(object sender, RoutedEventArgs e)
    {
        if (sender is not CheckBox selectedCheckBox ||
            selectedCheckBox.DataContext is not PlaybackDeviceInfo selectedDevice)
            return;

        foreach (var device in outputDevices)
        {
            if (!ReferenceEquals(device, selectedDevice))
                device.IsSelected = false;
        }
    }

    private void RebuildOutputDeviceList()
    {
        var sourceId = (SourceDeviceComboBox.SelectedItem as PlaybackDeviceInfo)?.Id;
        outputDevices.Clear();

        foreach (var device in allDevices)
        {
            if (string.Equals(device.Id, sourceId, StringComparison.OrdinalIgnoreCase))
            {
                device.IsSelected = false;
                continue;
            }

            outputDevices.Add(device);
        }
    }

    private void UpdateDeviceStatus()
    {
        OutputEmptyText.Visibility = outputDevices.Count == 0
            ? Visibility.Visible
            : Visibility.Collapsed;

        DeviceStatusText.Text = allDevices.Count switch
        {
            0 => "No active playback devices found.",
            1 => "1 active playback device found. No other output devices are available.",
            _ => $"{allDevices.Count} active playback devices found."
        };
    }
}
