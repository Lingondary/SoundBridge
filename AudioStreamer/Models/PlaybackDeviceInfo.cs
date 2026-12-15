using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace AudioStreamer.Models;

public sealed class PlaybackDeviceInfo : INotifyPropertyChanged
{
    private bool isSelected;
    private bool isSource;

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
            if (isSelected == value || (value && IsSource)) return;
            isSelected = value;
            OnPropertyChanged();
        }
    }

    public bool IsSource
    {
        get => isSource;
        set
        {
            if (isSource == value) return;
            isSource = value;
            if (isSource) IsSelected = false;
            OnPropertyChanged();
            OnPropertyChanged(nameof(IsAvailableAsOutput));
        }
    }

    public bool IsAvailableAsOutput => !IsSource;
    public event PropertyChangedEventHandler? PropertyChanged;

    private void OnPropertyChanged([CallerMemberName] string? propertyName = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
}
