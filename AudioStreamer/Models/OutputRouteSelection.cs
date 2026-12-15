using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace AudioStreamer.Models;

public sealed class OutputRouteSelection : INotifyPropertyChanged
{
    private PlaybackDeviceInfo? selectedDevice;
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
    public event PropertyChangedEventHandler? PropertyChanged;
    private void OnPropertyChanged([CallerMemberName] string? propertyName = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
}
