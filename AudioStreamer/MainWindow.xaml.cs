using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using AudioStreamer.Models;
using AudioStreamer.Services;

namespace AudioStreamer;

public partial class MainWindow : Window
{
    private readonly PlaybackDeviceCatalog deviceCatalog = new();
    private readonly ObservableCollection<PlaybackDeviceInfo> outputDevices = [];
    private bool isRefreshing;

    public MainWindow()
    {
        InitializeComponent();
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
            outputDevices.Clear();

            foreach (var device in discovered)
            {
                device.IsSelected = selectedOutputIds.Contains(device.Id);
                outputDevices.Add(device);
            }

            SourceDeviceComboBox.ItemsSource = outputDevices;
            SourceDeviceComboBox.SelectedItem =
                outputDevices.FirstOrDefault(d => string.Equals(d.Id, previousSourceId, StringComparison.OrdinalIgnoreCase))
                ?? outputDevices.FirstOrDefault(d => d.IsDefault)
                ?? outputDevices.FirstOrDefault();

            UpdateSourceDeviceState();
            OutputEmptyText.Visibility = outputDevices.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            DeviceStatusText.Text = outputDevices.Count switch
            {
                0 => "No active playback devices found.",
                1 => "1 active playback device found.",
                _ => $"{outputDevices.Count} active playback devices found."
            };
        }
        catch (Exception exception)
        {
            outputDevices.Clear();
            SourceDeviceComboBox.ItemsSource = null;
            OutputEmptyText.Visibility = Visibility.Visible;
            DeviceStatusText.Text = "Could not enumerate playback devices.";
            MessageBox.Show(this, $"Windows audio device discovery failed.\n\n{exception.Message}",
                "Audio device discovery", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            RefreshDevicesButton.IsEnabled = true;
            isRefreshing = false;
        }
    }

    private void SourceDeviceComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e) =>
        UpdateSourceDeviceState();

    private void UpdateSourceDeviceState()
    {
        var sourceId = (SourceDeviceComboBox.SelectedItem as PlaybackDeviceInfo)?.Id;
        foreach (var device in outputDevices)
        {
            device.IsSource = string.Equals(device.Id, sourceId, StringComparison.OrdinalIgnoreCase);
        }
    }
}
