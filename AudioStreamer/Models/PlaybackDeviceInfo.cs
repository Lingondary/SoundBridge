using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace AudioStreamer.Models;

public sealed class PlaybackDeviceInfo : INotifyPropertyChanged
{
    private bool isSelected;

    public PlaybackDeviceInfo(string id, string name, bool isDefault)
    {
        Id = id;
        Name = name;
        IsDefault = isDefault;
    }

    public string Id { get; }
    public string Name { get; }
    public bool IsDefault { get; }
    public string DisplayName => IsDefault ? $"{Name} (Default)" : Name;

    public bool IsSelected
    {
        get => isSelected;
        set
        {
            if (isSelected == value) return;
            isSelected = value;
            OnPropertyChanged();
        }
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    private void OnPropertyChanged([CallerMemberName] string? propertyName = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
}
