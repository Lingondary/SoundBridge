using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using AudioStreamer.Models;
using AudioStreamer.Services;

namespace AudioStreamer;

public partial class MainWindow : Window
{
    private readonly PlaybackDeviceCatalog deviceCatalog = new();
    private readonly ObservableCollection<PlaybackDeviceInfo> allDevices = [];
    private readonly ObservableCollection<PlaybackDeviceInfo> outputDevices = [];
    private bool isRefreshing;
    private bool isUpdatingSourceSelection;

    public MainWindow()
    {
        InitializeComponent();
        SourceDeviceComboBox.ItemsSource = allDevices;
        OutputDevicesList.ItemsSource = outputDevices;
    }

    private async void MainWindow_Loaded(object sender, RoutedEventArgs e) =>
        await RefreshDevicesAsync();

    private async void RefreshDevicesButton_Click(object sender, RoutedEventArgs e) =>
        await RefreshDevicesAsync();

    private async Task RefreshDevicesAsync()
    {
        if (isRefreshing) return;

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

    private void RebuildOutputDeviceList()
    {
        var sourceId = (SourceDeviceComboBox.SelectedItem as PlaybackDeviceInfo)?.Id;

        // The source is not present in the output collection at all.
        // This makes selecting it as a destination impossible in the UI and data model.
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
