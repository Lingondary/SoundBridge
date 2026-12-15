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
    private MMDevice? outputDevice;
    private WasapiRecorder? recorder;
    private WasapiPlayer? player;
    private AudioRingBuffer? audioBuffer;
    private WaveFormat? captureFormat;
    private long capturedBytes;
    private Exception? lastError;

    public long CapturedBytes => Interlocked.Read(ref capturedBytes);
    public long PlayedBytes => audioBuffer?.PlayedBytes ?? 0;
    public double BufferedMilliseconds => audioBuffer?.BufferedMilliseconds ?? 0;
    public int PlaybackLatencyMilliseconds => player?.LatencyMilliseconds ?? 0;
    public bool IsLowLatencyActive => player?.LowLatencyActive ?? false;
    public string? LowLatencyUnavailableReason => player?.LowLatencyUnavailableReason;
    public string? FormatDescription => captureFormat is null
        ? null
        : $"{captureFormat.SampleRate:N0} Hz, {captureFormat.Channels} ch, " +
          $"{captureFormat.BitsPerSample}-bit {captureFormat.Encoding}";
    public Exception? LastError => Volatile.Read(ref lastError);
    public bool IsRunning =>
        (recorder?.CaptureState is CaptureState.Starting or CaptureState.Capturing) &&
        player?.PlaybackState == PlaybackState.Playing;

    public async Task StartAsync(string sourceId, string outputId)
    {
        if (recorder is not null || player is not null)
            throw new InvalidOperationException("Audio streaming is already initialized.");

        try
        {
            enumerator = new MMDeviceEnumerator();
            sourceDevice = enumerator.GetDevice(sourceId);
            outputDevice = enumerator.GetDevice(outputId);

            recorder = new WasapiRecorderBuilder()
                .WithDevice(sourceDevice)
                .WithLoopbackCapture()
                .WithBufferLength(CaptureBufferMilliseconds)
                .WithMmcssThreadPriority("Pro Audio")
                .Build();

            captureFormat = recorder.WaveFormat;
            audioBuffer = new AudioRingBuffer(captureFormat, MaximumQueuedAudioMilliseconds);

            player = new WasapiPlayerBuilder()
                .WithDevice(outputDevice)
                .WithSharedMode()
                .WithLatency(RequestedPlaybackLatencyMilliseconds)
                .WithLowLatency()
                .WithMmcssThreadPriority("Pro Audio")
                .Build();

            player.Init(audioBuffer);
            player.PlaybackStopped += OnPlaybackStopped;
            player.Play();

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
        var currentRecorder = recorder;
        recorder = null;

        if (currentRecorder is not null)
        {
            currentRecorder.DataAvailable -= OnDataAvailable;
            currentRecorder.RecordingStopped -= OnRecordingStopped;
            try { currentRecorder.StopRecording(); } catch { }
            try { await currentRecorder.DisposeAsync().ConfigureAwait(false); } catch { }
        }

        var currentPlayer = player;
        player = null;

        if (currentPlayer is not null)
        {
            currentPlayer.PlaybackStopped -= OnPlaybackStopped;
            try { currentPlayer.Stop(); } catch { }
            try { await currentPlayer.DisposeAsync().ConfigureAwait(false); } catch { }
        }

        audioBuffer = null;
        captureFormat = null;

        sourceDevice?.Dispose();
        sourceDevice = null;
        outputDevice?.Dispose();
        outputDevice = null;
        enumerator?.Dispose();
        enumerator = null;
    }

    private void OnDataAvailable(ReadOnlySpan<byte> buffer, AudioClientBufferFlags flags,
        long devicePosition, long qpcPosition)
    {
        audioBuffer?.Write(buffer);
        Interlocked.Add(ref capturedBytes, buffer.Length);
    }

    private void OnRecordingStopped(object? sender, StoppedEventArgs args)
    {
        if (args.Exception is not null)
            Volatile.Write(ref lastError, args.Exception);
    }

    private void OnPlaybackStopped(object? sender, StoppedEventArgs args)
    {
        if (args.Exception is not null)
            Volatile.Write(ref lastError, args.Exception);
    }

    private sealed class AudioRingBuffer : IWaveProvider
    {
        private readonly byte[] buffer;
        private readonly object sync = new();
        private readonly int blockAlign;
        private readonly int maximumQueuedBytes;
        private int readPosition;
        private int writePosition;
        private int count;
        private long playedBytes;

        public AudioRingBuffer(WaveFormat waveFormat, int maximumQueuedMilliseconds)
        {
            WaveFormat = waveFormat;
            blockAlign = waveFormat.BlockAlign;

            var requestedBytes = (int)((long)waveFormat.AverageBytesPerSecond *
                maximumQueuedMilliseconds / 1000);
            maximumQueuedBytes = Math.Max(blockAlign,
                requestedBytes - requestedBytes % blockAlign);

            var capacity = Math.Max(maximumQueuedBytes * 2, waveFormat.AverageBytesPerSecond / 4);
            capacity -= capacity % blockAlign;
            buffer = new byte[Math.Max(capacity, blockAlign)];
        }

        public WaveFormat WaveFormat { get; }
        public long PlayedBytes => Interlocked.Read(ref playedBytes);

        public double BufferedMilliseconds
        {
            get
            {
                lock (sync)
                    return count * 1000d / WaveFormat.AverageBytesPerSecond;
            }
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
                    var discard = Math.Min(count,
                        ((overflow + blockAlign - 1) / blockAlign) * blockAlign);
                    readPosition = (readPosition + discard) % buffer.Length;
                    count -= discard;
                }

                var firstPart = Math.Min(length, buffer.Length - writePosition);
                source[..firstPart].CopyTo(buffer.AsSpan(writePosition, firstPart));
                var remaining = length - firstPart;
                if (remaining > 0)
                    source[firstPart..].CopyTo(buffer.AsSpan(0, remaining));

                writePosition = (writePosition + length) % buffer.Length;
                count += length;
            }
        }

        public int Read(Span<byte> destination)
        {
            destination.Clear();
            var requested = destination.Length - destination.Length % blockAlign;
            int copied;

            lock (sync)
            {
                copied = Math.Min(count, requested);
                copied -= copied % blockAlign;

                if (copied > 0)
                {
                    var firstPart = Math.Min(copied, buffer.Length - readPosition);
                    buffer.AsSpan(readPosition, firstPart).CopyTo(destination);
                    var remaining = copied - firstPart;
                    if (remaining > 0)
                        buffer.AsSpan(0, remaining).CopyTo(destination[firstPart..]);

                    readPosition = (readPosition + copied) % buffer.Length;
                    count -= copied;
                }
            }

            if (copied > 0)
                Interlocked.Add(ref playedBytes, copied);

            return destination.Length;
        }
    }
}