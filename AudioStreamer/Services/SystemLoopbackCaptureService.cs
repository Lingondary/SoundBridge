using System.Threading;
using NAudio.CoreAudioApi;
using NAudio.Wave;

namespace AudioStreamer.Services;

public sealed class SystemLoopbackCaptureService : IAsyncDisposable
{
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
                .WithBufferLength(50)
                .WithMmcssThreadPriority("Pro Audio")
                .Build();

            captureFormat = recorder.WaveFormat;
            audioBuffer = new AudioRingBuffer(captureFormat,
                Math.Max(captureFormat.AverageBytesPerSecond * 2, captureFormat.BlockAlign * 1024));

            player = new WasapiPlayerBuilder()
                .WithDevice(outputDevice)
                .WithSharedMode()
                .WithLatency(80)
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
        private int readPosition;
        private int writePosition;
        private int count;
        private long playedBytes;

        public AudioRingBuffer(WaveFormat waveFormat, int capacity)
        {
            WaveFormat = waveFormat;
            blockAlign = waveFormat.BlockAlign;
            var alignedCapacity = capacity - capacity % blockAlign;
            buffer = new byte[Math.Max(alignedCapacity, blockAlign)];
        }

        public WaveFormat WaveFormat { get; }
        public long PlayedBytes => Interlocked.Read(ref playedBytes);

        public void Write(ReadOnlySpan<byte> source)
        {
            var length = source.Length - source.Length % blockAlign;
            if (length <= 0) return;

            source = source[..length];
            if (length > buffer.Length)
            {
                source = source[(length - buffer.Length)..];
                length = source.Length;
            }

            lock (sync)
            {
                var overflow = count + length - buffer.Length;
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
