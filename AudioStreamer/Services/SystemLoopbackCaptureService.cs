using System.Threading;
using NAudio.CoreAudioApi;
using NAudio.Wave;

namespace AudioStreamer.Services;

public sealed class SystemLoopbackCaptureService : IAsyncDisposable
{
    private const int CaptureBufferMilliseconds = 10;
    private const int RequestedPlaybackLatencyMilliseconds = 20;
    private const int MaximumQueuedAudioMilliseconds = 60;
    private MMDeviceEnumerator? enumerator;
    private MMDevice? sourceDevice;
    private WasapiRecorder? recorder;
    private readonly List<OutputSession> outputs = [];
    private WaveFormat? captureFormat;
    private long capturedBytes;
    private Exception? lastError;
    private bool disposed;

    public long CapturedBytes => Interlocked.Read(ref capturedBytes);
    public string? FormatDescription => captureFormat is null ? null :
        $"{captureFormat.SampleRate:N0} Hz, {captureFormat.Channels} ch, {captureFormat.BitsPerSample}-bit {captureFormat.Encoding}";
    public Exception? LastError => Volatile.Read(ref lastError);
    public IReadOnlyList<OutputStatus> OutputStatuses => outputs.Select(output => output.GetStatus()).ToArray();
    public bool IsRunning =>
        (recorder?.CaptureState is CaptureState.Starting or CaptureState.Capturing) &&
        outputs.Any(output => output.IsRunning);

    public async Task StartAsync(string sourceId, IReadOnlyCollection<string> outputIds)
    {
        if (recorder is not null || outputs.Count > 0)
            throw new InvalidOperationException("Audio streaming is already initialized.");
        if (outputIds.Count == 0)
            throw new ArgumentException("Select at least one output device.", nameof(outputIds));
        if (outputIds.Distinct(StringComparer.OrdinalIgnoreCase).Count() != outputIds.Count)
            throw new ArgumentException("An output device can only be selected once.", nameof(outputIds));
        if (outputIds.Contains(sourceId, StringComparer.OrdinalIgnoreCase))
            throw new ArgumentException("The source device cannot also be an output.", nameof(outputIds));

        try
        {
            enumerator = new MMDeviceEnumerator();
            sourceDevice = enumerator.GetDevice(sourceId);
            recorder = new WasapiRecorderBuilder().WithDevice(sourceDevice)
                .WithLoopbackCapture().WithBufferLength(CaptureBufferMilliseconds)
                .WithMmcssThreadPriority("Pro Audio").Build();
            captureFormat = recorder.WaveFormat;

            foreach (var outputId in outputIds)
            {
                var device = enumerator.GetDevice(outputId);
                try
                {
                    var output = new OutputSession(device, captureFormat,
                        MaximumQueuedAudioMilliseconds, RequestedPlaybackLatencyMilliseconds);
                    outputs.Add(output);
                    output.Start();
                }
                catch
                {
                    if (!outputs.Any(output => output.OwnsDevice(device)))
                        device.Dispose();
                    throw;
                }
            }

            recorder.DataAvailable += OnDataAvailable;
            recorder.RecordingStopped += OnRecordingStopped;
            recorder.StartRecording();
        }
        catch
        {
            await DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (disposed) return;
        disposed = true;
        var currentRecorder = recorder;
        recorder = null;
        if (currentRecorder is not null)
        {
            currentRecorder.DataAvailable -= OnDataAvailable;
            currentRecorder.RecordingStopped -= OnRecordingStopped;
            try { currentRecorder.StopRecording(); } catch { }
            try { await currentRecorder.DisposeAsync().ConfigureAwait(false); } catch { }
        }
        foreach (var output in outputs)
            try { await output.DisposeAsync().ConfigureAwait(false); } catch { }
        outputs.Clear();
        sourceDevice?.Dispose();
        sourceDevice = null;
        enumerator?.Dispose();
        enumerator = null;
        captureFormat = null;
    }

    private void OnDataAvailable(ReadOnlySpan<byte> buffer, AudioClientBufferFlags flags,
        long devicePosition, long qpcPosition)
    {
        foreach (var output in outputs)
            output.Write(buffer);
        Interlocked.Add(ref capturedBytes, buffer.Length);
    }

    private void OnRecordingStopped(object? sender, StoppedEventArgs args)
    {
        if (args.Exception is not null)
            Volatile.Write(ref lastError, args.Exception);
    }

    private sealed class OutputSession : IAsyncDisposable
    {
        private readonly MMDevice device;
        private readonly AudioRingBuffer buffer;
        private readonly WasapiPlayer player;
        private Exception? lastError;
        private bool started;

        public OutputSession(MMDevice device, WaveFormat format, int maximumQueuedMilliseconds,
            int requestedLatencyMilliseconds)
        {
            this.device = device;
            buffer = new AudioRingBuffer(format, maximumQueuedMilliseconds);
            player = new WasapiPlayerBuilder().WithDevice(device).WithSharedMode()
                .WithLatency(requestedLatencyMilliseconds).WithLowLatency()
                .WithMmcssThreadPriority("Pro Audio").Build();
            player.Init(buffer);
            player.PlaybackStopped += Player_PlaybackStopped;
        }

        public bool IsRunning => started && player.PlaybackState == PlaybackState.Playing;
        public bool OwnsDevice(MMDevice candidate) => ReferenceEquals(device, candidate);
        public void Start() { player.Play(); started = true; }
        public void Write(ReadOnlySpan<byte> data) { if (IsRunning) buffer.Write(data); }

        public OutputStatus GetStatus() => new(device.FriendlyName, IsRunning,
            Volatile.Read(ref lastError)?.Message, buffer.BufferedMilliseconds,
            player.LatencyMilliseconds, player.LowLatencyActive, player.LowLatencyUnavailableReason);

        private void Player_PlaybackStopped(object? sender, StoppedEventArgs args)
        {
            if (args.Exception is not null)
                Volatile.Write(ref lastError, args.Exception);
        }

        public async ValueTask DisposeAsync()
        {
            player.PlaybackStopped -= Player_PlaybackStopped;
            try { if (started) player.Stop(); } catch { }
            try { await player.DisposeAsync().ConfigureAwait(false); } catch { }
            device.Dispose();
        }
    }

    public sealed record OutputStatus(string DeviceName, bool IsRunning, string? Error,
        double BufferedMilliseconds, int PlaybackLatencyMilliseconds, bool IsLowLatencyActive,
        string? LowLatencyUnavailableReason);

    private sealed class AudioRingBuffer : IWaveProvider
    {
        private readonly byte[] buffer;
        private readonly object sync = new();
        private readonly int blockAlign;
        private readonly int maximumQueuedBytes;
        private int readPosition, writePosition, count;

        public AudioRingBuffer(WaveFormat waveFormat, int maximumQueuedMilliseconds)
        {
            WaveFormat = waveFormat;
            blockAlign = waveFormat.BlockAlign;
            var requestedBytes = (int)((long)waveFormat.AverageBytesPerSecond * maximumQueuedMilliseconds / 1000);
            maximumQueuedBytes = Math.Max(blockAlign, requestedBytes - requestedBytes % blockAlign);
            var capacity = Math.Max(maximumQueuedBytes * 2, waveFormat.AverageBytesPerSecond / 4);
            capacity -= capacity % blockAlign;
            buffer = new byte[Math.Max(capacity, blockAlign)];
        }

        public WaveFormat WaveFormat { get; }
        public double BufferedMilliseconds
        {
            get { lock (sync) return count * 1000d / WaveFormat.AverageBytesPerSecond; }
        }

        public void Write(ReadOnlySpan<byte> source)
        {
            var length = source.Length - source.Length % blockAlign;
            if (length <= 0) return;
            if (length > maximumQueuedBytes)
            {
                source = source[(length - maximumQueuedBytes)..];
                length = maximumQueuedBytes;
            }
            lock (sync)
            {
                var overflow = count + length - maximumQueuedBytes;
                if (overflow > 0)
                {
                    var discard = Math.Min(count, ((overflow + blockAlign - 1) / blockAlign) * blockAlign);
                    readPosition = (readPosition + discard) % buffer.Length;
                    count -= discard;
                }
                var firstPart = Math.Min(length, buffer.Length - writePosition);
                source[..firstPart].CopyTo(buffer.AsSpan(writePosition, firstPart));
                var remaining = length - firstPart;
                if (remaining > 0) source[firstPart..].CopyTo(buffer.AsSpan(0, remaining));
                writePosition = (writePosition + length) % buffer.Length;
                count += length;
            }
        }

        public int Read(Span<byte> destination)
        {
            destination.Clear();
            var requested = destination.Length - destination.Length % blockAlign;
            lock (sync)
            {
                var copied = Math.Min(count, requested);
                copied -= copied % blockAlign;
                if (copied > 0)
                {
                    var firstPart = Math.Min(copied, buffer.Length - readPosition);
                    buffer.AsSpan(readPosition, firstPart).CopyTo(destination);
                    var remaining = copied - firstPart;
                    if (remaining > 0) buffer.AsSpan(0, remaining).CopyTo(destination[firstPart..]);
                    readPosition = (readPosition + copied) % buffer.Length;
                    count -= copied;
                }
            }
            return destination.Length;
        }
    }
}
