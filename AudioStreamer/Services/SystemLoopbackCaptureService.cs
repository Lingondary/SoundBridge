using System.Threading;
using NAudio.CoreAudioApi;
using NAudio.Wave;

namespace AudioStreamer.Services;

public sealed class SystemLoopbackCaptureService : IAsyncDisposable
{
    private MMDeviceEnumerator? enumerator;
    private MMDevice? device;
    private WasapiRecorder? recorder;
    private long capturedBytes;

    public long CapturedBytes => Interlocked.Read(ref capturedBytes);
    public string? FormatDescription => recorder is null
        ? null
        : $"{recorder.WaveFormat.SampleRate:N0} Hz, {recorder.WaveFormat.Channels} ch, " +
          $"{recorder.WaveFormat.BitsPerSample}-bit {recorder.WaveFormat.Encoding}";
    public Exception? LastError { get; private set; }
    public bool IsRunning => recorder?.CaptureState is CaptureState.Starting or CaptureState.Capturing;

    public void Start(string deviceId)
    {
        if (recorder is not null)
            throw new InvalidOperationException("Loopback capture is already initialized.");

        try
        {
            enumerator = new MMDeviceEnumerator();
            device = enumerator.GetDevice(deviceId);

            recorder = new WasapiRecorderBuilder()
                .WithDevice(device)
                .WithLoopbackCapture()
                .WithBufferLength(50)
                .WithMmcssThreadPriority("Pro Audio")
                .Build();

            recorder.DataAvailable += OnDataAvailable;
            recorder.RecordingStopped += OnRecordingStopped;
            recorder.StartRecording();
        }
        catch
        {
            DisposeResources();
            throw;
        }
    }

    public async ValueTask DisposeAsync()
    {
        var currentRecorder = recorder;
        recorder = null;

        if (currentRecorder is not null)
        {
            currentRecorder.StopRecording();
            await currentRecorder.DisposeAsync().ConfigureAwait(false);
        }

        device?.Dispose();
        device = null;
        enumerator?.Dispose();
        enumerator = null;
    }

    private void OnDataAvailable(ReadOnlySpan<byte> buffer, AudioClientBufferFlags flags,
        long devicePosition, long qpcPosition)
    {
        Interlocked.Add(ref capturedBytes, buffer.Length);
    }

    private void OnRecordingStopped(object? sender, StoppedEventArgs args)
    {
        LastError = args.Exception;
    }

    private void DisposeResources()
    {
        recorder?.Dispose();
        recorder = null;
        device?.Dispose();
        device = null;
        enumerator?.Dispose();
        enumerator = null;
    }
}
