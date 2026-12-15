using AudioStreamer.Models;
using NAudio.CoreAudioApi;

namespace AudioStreamer.Services;

public sealed class PlaybackDeviceCatalog
{
    public IReadOnlyList<PlaybackDeviceInfo> GetPlaybackDevices()
    {
        using var enumerator = new MMDeviceEnumerator();
        using var endpoints = enumerator.EnumerateAudioEndPoints(DataFlow.Render, DeviceState.Active);

        string? defaultDeviceId = null;
        if (enumerator.TryGetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia, out var defaultDevice)
            && defaultDevice is not null)
        {
            using (defaultDevice)
            {
                defaultDeviceId = defaultDevice.ID;
            }
        }

        var result = new List<PlaybackDeviceInfo>(endpoints.Count);
        foreach (var endpoint in endpoints)
        {
            using (endpoint)
            {
                result.Add(new PlaybackDeviceInfo(
                    endpoint.ID,
                    endpoint.FriendlyName,
                    string.Equals(endpoint.ID, defaultDeviceId, StringComparison.OrdinalIgnoreCase)));
            }
        }

        return result
            .OrderByDescending(device => device.IsDefault)
            .ThenBy(device => device.Name, StringComparer.CurrentCultureIgnoreCase)
            .ToArray();
    }
}
