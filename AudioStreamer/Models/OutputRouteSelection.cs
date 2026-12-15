using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace AudioStreamer.Models;

public sealed class OutputRouteSelection : INotifyPropertyChanged
{
    private PlaybackDeviceInfo? selectedDevice;
    private int volumePercent = 100;
    private bool isMuted;
    private bool isDeviceSelectionEnabled = true;

    public PlaybackDeviceInfo? SelectedDevice
    {
        get => selectedDevice;
        set
        {
            if (ReferenceEquals(selectedDevice, value)) return;
            selectedDevice = value;
            OnPropertyChanged();
        }
    }

    public int VolumePercent
    {
        get => volumePercent;
        set
        {
            var clamped = Math.Clamp(value, 0, 100);
            if (volumePercent == clamped) return;
            volumePercent = clamped;
            OnPropertyChanged();
            OnPropertyChanged(nameof(VolumeLabel));
        }
    }

    public bool IsMuted
    {
        get => isMuted;
        set
        {
            if (isMuted == value) return;
            isMuted = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(MuteLabel));
        }
    }

    public bool IsDeviceSelectionEnabled
    {
        get => isDeviceSelectionEnabled;
        set
        {
            if (isDeviceSelectionEnabled == value) return;
            isDeviceSelectionEnabled = value;
            OnPropertyChanged();
        }
    }

    public string VolumeLabel => $"{VolumePercent}%";
    public string MuteLabel => IsMuted ? "Muted" : "Mute";

    public event PropertyChangedEventHandler? PropertyChanged;

    private void OnPropertyChanged([CallerMemberName] string? propertyName = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
}