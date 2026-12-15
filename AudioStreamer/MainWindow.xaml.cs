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
    private readonly ObservableCollection<PlaybackDeviceInfo> availableOutputDevices = [];
    private readonly ObservableCollection<OutputRouteSelection> outputRoutes = [];
    private readonly DispatcherTimer captureUiTimer = new() { Interval = TimeSpan.FromMilliseconds(250) };
    private SystemLoopbackCaptureService? captureService;
    private bool isRefreshing, isUpdatingSourceSelection, isStoppingCapture;

    public ObservableCollection<PlaybackDeviceInfo> AvailableOutputDevices => availableOutputDevices;

    public MainWindow()
    {
        InitializeComponent();
        SourceDeviceComboBox.ItemsSource = allDevices;
        OutputRoutesList.ItemsSource = outputRoutes;
        captureUiTimer.Tick += CaptureUiTimer_Tick;
    }

    private async void MainWindow_Loaded(object sender, RoutedEventArgs e) => await RefreshDevicesAsync();
    private async void RefreshDevicesButton_Click(object sender, RoutedEventArgs e) => await RefreshDevicesAsync();
    private void AddOutputRouteButton_Click(object sender, RoutedEventArgs e) => AddOutputRoute();

    private void RemoveOutputRouteButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: OutputRouteSelection route }) outputRoutes.Remove(route);
        UpdateOutputSummary();
    }

    private async void ToggleCaptureButton_Click(object sender, RoutedEventArgs e)
    {
        if (captureService is not null) { await StopCaptureAsync(); return; }
        if (SourceDeviceComboBox.SelectedItem is not PlaybackDeviceInfo source)
        {
            ShowValidationMessage("Select a source device first.");
            return;
        }

        var selectedOutputs = outputRoutes.Select(route => route.SelectedDevice)
            .Where(device => device is not null).Cast<PlaybackDeviceInfo>().ToList();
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

        ToggleCaptureButton.IsEnabled = false;
        CaptureStatusText.Text = "Starting audio stream...";
        var service = new SystemLoopbackCaptureService();
        try
        {
            await service.StartAsync(source.Id, selectedOutputs.Select(device => device.Id).ToArray());
            captureService = service;
            SetConfigurationEnabled(false);
            ToggleCaptureButton.Content = "Stop streaming";
            CaptureStatusText.Text = $"Streaming from {source.Name} to {selectedOutputs.Count} output device(s) — {service.FormatDescription}";
            captureUiTimer.Start();
        }
        catch (Exception exception)
        {
            await service.DisposeAsync();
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
        CaptureStatusText.Text = $"Streaming — {activeCount}/{statuses.Count} outputs active — {captureService.FormatDescription}\n{summary}";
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
        DeviceStatusText.Text = "Looking for playback devices...";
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
                !availableOutputDevices.Any(device => device.Id == route.SelectedDevice.Id))
                route.SelectedDevice = null;
        UpdateDeviceStatus();
        UpdateOutputSummary();
    }

    private void OutputDeviceComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e) => UpdateOutputSummary();
    private void AddOutputRoute() { outputRoutes.Add(new OutputRouteSelection()); UpdateOutputSummary(); }

    private void RebuildAvailableOutputDevices()
    {
        var sourceId = (SourceDeviceComboBox.SelectedItem as PlaybackDeviceInfo)?.Id;
        var allowedDevices = allDevices
            .Where(device => !string.Equals(device.Id, sourceId, StringComparison.OrdinalIgnoreCase))
            .ToList();

        foreach (var existing in availableOutputDevices.ToArray())
            if (!allowedDevices.Any(device => device.Id == existing.Id))
                availableOutputDevices.Remove(existing);

        foreach (var device in allowedDevices)
            if (!availableOutputDevices.Any(existing => existing.Id == device.Id))
                availableOutputDevices.Add(device);
    }

    private void UpdateDeviceStatus() => DeviceStatusText.Text = allDevices.Count switch
    {
        0 => "No active playback devices found.",
        1 => "1 active playback device found. No other output devices are available.",
        _ => $"{allDevices.Count} active playback devices found."
    };

    private void UpdateOutputSummary()
    {
        var count = outputRoutes.Count(route => route.SelectedDevice is not null);
        OutputSummaryText.Text = count == 0 ? "No output devices selected." : $"{count} output device(s) selected.";
    }

    private void SetConfigurationEnabled(bool enabled)
    {
        SourceDeviceComboBox.IsEnabled = enabled;
        OutputRoutesList.IsEnabled = enabled;
        AddOutputRouteButton.IsEnabled = enabled;
        RefreshDevicesButton.IsEnabled = enabled;
    }

    private void ShowValidationMessage(string message) =>
        MessageBox.Show(this, message, "Audio routing", MessageBoxButton.OK, MessageBoxImage.Information);
}
