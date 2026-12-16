using System.Buffers;
using System.Buffers.Binary;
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

    public async Task StartAsync(string sourceId, IReadOnlyCollection<string> outputIds,
        IReadOnlyDictionary<string, OutputSettings>? outputSettings = null)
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
            EnsureGainFormatSupported(captureFormat);

            foreach (var outputId in outputIds)
            {
                var device = enumerator.GetDevice(outputId);
                try
                {
                    var initialVolume = 100;
                    var initiallyMuted = false;
                    if (outputSettings is not null && outputSettings.TryGetValue(outputId, out var setting))
                    {
                        initialVolume = setting.VolumePercent;
                        initiallyMuted = setting.IsMuted;
                    }
                    var output = new OutputSession(device, captureFormat,
                        MaximumQueuedAudioMilliseconds, RequestedPlaybackLatencyMilliseconds,
                        initialVolume, initiallyMuted);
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

    public void SetOutputVolume(string deviceId, int volumePercent)
    {
        var output = outputs.FirstOrDefault(item => string.Equals(item.DeviceId, deviceId, StringComparison.OrdinalIgnoreCase));
        output?.SetVolumePercent(volumePercent);
    }

    public void SetOutputMuted(string deviceId, bool isMuted)
    {
        var output = outputs.FirstOrDefault(item => string.Equals(item.DeviceId, deviceId, StringComparison.OrdinalIgnoreCase));
        output?.SetMuted(isMuted);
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

    private static void EnsureGainFormatSupported(WaveFormat format)
    {
        var encoding = format.Encoding;
        if (encoding == WaveFormatEncoding.Extensible && format is WaveFormatExtensible extensible)
        {
            if (extensible.SubFormat == new Guid("00000003-0000-0010-8000-00aa00389b71"))
                encoding = WaveFormatEncoding.IeeeFloat;
            else if (extensible.SubFormat == new Guid("00000001-0000-0010-8000-00aa00389b71"))
                encoding = WaveFormatEncoding.Pcm;
        }

        var supported = encoding == WaveFormatEncoding.IeeeFloat && format.BitsPerSample == 32
            || encoding == WaveFormatEncoding.Pcm && format.BitsPerSample is 8 or 16 or 24 or 32;
        if (!supported)
            throw new NotSupportedException(
                $"The source audio format ({format.Encoding}, {format.BitsPerSample}-bit) is not supported for per-output volume and mute.");
    }

    public sealed record OutputSettings(int VolumePercent, bool IsMuted);

    private sealed class OutputSession : IAsyncDisposable
    {
        private readonly MMDevice device;
        private readonly AudioRingBuffer buffer;
        private readonly WasapiPlayer player;
        private readonly WaveFormat format;
        private int volumePercent;
        private int muted;
        private readonly int fadeInTotalFrames;
        private int fadeInFramesRemaining;
        private Exception? lastError;
        private bool started;

        public OutputSession(MMDevice device, WaveFormat format, int maximumQueuedMilliseconds,
            int requestedLatencyMilliseconds, int initialVolumePercent, bool initiallyMuted)
        {
            this.device = device;
            this.format = format;
            // Fade the first 20 ms of audio in to avoid a discontinuity when
            // the output endpoint starts receiving non-silent samples.
            fadeInTotalFrames = Math.Max(1, format.SampleRate / 50);
            fadeInFramesRemaining = fadeInTotalFrames;
            volumePercent = Math.Clamp(initialVolumePercent, 0, 100);
            muted = initiallyMuted ? 1 : 0;
            buffer = new AudioRingBuffer(format, maximumQueuedMilliseconds);
            player = new WasapiPlayerBuilder().WithDevice(device).WithSharedMode()
                .WithLatency(requestedLatencyMilliseconds).WithLowLatency()
                .WithMmcssThreadPriority("Pro Audio").Build();
            player.Init(buffer);
            player.PlaybackStopped += Player_PlaybackStopped;
        }

        public string DeviceId => device.ID;
        public bool IsRunning => started && player.PlaybackState == PlaybackState.Playing;
        public bool OwnsDevice(MMDevice candidate) => ReferenceEquals(device, candidate);
        public void SetVolumePercent(int value) => Interlocked.Exchange(ref volumePercent, Math.Clamp(value, 0, 100));
        public void SetMuted(bool value) => Interlocked.Exchange(ref muted, value ? 1 : 0);
        public void Start() { player.Play(); started = true; }

        public void Write(ReadOnlySpan<byte> data)
        {
            if (!IsRunning) return;
            var currentVolume = Volatile.Read(ref volumePercent);
            var isMuted = Volatile.Read(ref muted) != 0;
            var remainingFadeFrames = Volatile.Read(ref fadeInFramesRemaining);
            if (currentVolume == 100 && !isMuted && remainingFadeFrames <= 0)
            {
                buffer.Write(data);
                return;
            }

            var rented = ArrayPool<byte>.Shared.Rent(data.Length);
            try
            {
                var destination = rented.AsSpan(0, data.Length);
                ApplyGain(data, destination, format, isMuted ? 0f : currentVolume / 100f,
                    remainingFadeFrames, fadeInTotalFrames);
                var framesWritten = data.Length / format.BlockAlign;
                if (remainingFadeFrames > 0)
                    Interlocked.Exchange(ref fadeInFramesRemaining, Math.Max(0, remainingFadeFrames - framesWritten));
                buffer.Write(destination);
            }
            finally { ArrayPool<byte>.Shared.Return(rented); }
        }

        public OutputStatus GetStatus() => new(device.FriendlyName, IsRunning,
            Volatile.Read(ref lastError)?.Message, buffer.BufferedMilliseconds,
            player.LatencyMilliseconds, player.LowLatencyActive, player.LowLatencyUnavailableReason);

        private static void ApplyGain(ReadOnlySpan<byte> source, Span<byte> destination,
            WaveFormat waveFormat, float gain, int fadeFramesRemaining, int fadeTotalFrames)
        {
            var bytesPerSample = waveFormat.BitsPerSample / 8;
            if (bytesPerSample == 0 || source.Length % bytesPerSample != 0)
            {
                source.CopyTo(destination);
                return;
            }

            var encoding = waveFormat.Encoding;
            if (encoding == WaveFormatEncoding.Extensible && waveFormat is WaveFormatExtensible extensible)
            {
                if (extensible.SubFormat == new Guid("00000003-0000-0010-8000-00aa00389b71"))
                    encoding = WaveFormatEncoding.IeeeFloat;
                else if (extensible.SubFormat == new Guid("00000001-0000-0010-8000-00aa00389b71"))
                    encoding = WaveFormatEncoding.Pcm;
            }

            if (encoding == WaveFormatEncoding.IeeeFloat && waveFormat.BitsPerSample == 32)
            {
                for (var i = 0; i < source.Length; i += 4)
                {
                    var sample = BitConverter.Int32BitsToSingle(BinaryPrimitives.ReadInt32LittleEndian(source.Slice(i, 4)));
                    var frame = i / (4 * waveFormat.Channels);
                    var fade = GetFadeGain(frame, fadeFramesRemaining, fadeTotalFrames);
                    var scaled = Math.Clamp(sample * gain * fade, -1f, 1f);
                    BinaryPrimitives.WriteInt32LittleEndian(destination.Slice(i, 4), BitConverter.SingleToInt32Bits(scaled));
                }
                return;
            }

            if (encoding != WaveFormatEncoding.Pcm)
            {
                source.CopyTo(destination);
                return;
            }

            switch (waveFormat.BitsPerSample)
            {
                case 8:
                    for (var i = 0; i < source.Length; i++)
                    {
                        var frame = i / waveFormat.Channels;
                        var fade = GetFadeGain(frame, fadeFramesRemaining, fadeTotalFrames);
                        var sample = source[i] - 128;
                        destination[i] = (byte)(Math.Clamp((int)Math.Round(sample * gain * fade), -128, 127) + 128);
                    }
                    break;
                case 16:
                    for (var i = 0; i < source.Length; i += 2)
                    {
                        var frame = i / (2 * waveFormat.Channels);
                        var fade = GetFadeGain(frame, fadeFramesRemaining, fadeTotalFrames);
                        var sample = BinaryPrimitives.ReadInt16LittleEndian(source.Slice(i, 2));
                        var scaled = (short)Math.Clamp((int)Math.Round(sample * gain * fade), short.MinValue, short.MaxValue);
                        BinaryPrimitives.WriteInt16LittleEndian(destination.Slice(i, 2), scaled);
                    }
                    break;
                case 24:
                    for (var i = 0; i < source.Length; i += 3)
                    {
                        var frame = i / (3 * waveFormat.Channels);
                        var fade = GetFadeGain(frame, fadeFramesRemaining, fadeTotalFrames);
                        var sample = source[i] | (source[i + 1] << 8) | (source[i + 2] << 16);
                        if ((sample & 0x800000) != 0) sample |= unchecked((int)0xFF000000);
                        var scaled = (int)Math.Clamp(Math.Round(sample * (double)gain * fade), -8388608d, 8388607d);
                        destination[i] = (byte)scaled;
                        destination[i + 1] = (byte)(scaled >> 8);
                        destination[i + 2] = (byte)(scaled >> 16);
                    }
                    break;
                case 32:
                    for (var i = 0; i < source.Length; i += 4)
                    {
                        var frame = i / (4 * waveFormat.Channels);
                        var fade = GetFadeGain(frame, fadeFramesRemaining, fadeTotalFrames);
                        var sample = BinaryPrimitives.ReadInt32LittleEndian(source.Slice(i, 4));
                        var scaled = (int)Math.Clamp(Math.Round(sample * (double)gain * fade), int.MinValue, int.MaxValue);
                        BinaryPrimitives.WriteInt32LittleEndian(destination.Slice(i, 4), scaled);
                    }
                    break;
                default:
                    source.CopyTo(destination);
                    break;
            }
        }

        private static float GetFadeGain(int frameIndex, int framesRemaining, int totalFrames)
        {
            if (framesRemaining <= 0 || totalFrames <= 0) return 1f;
            return Math.Clamp((totalFrames - framesRemaining + frameIndex + 1) / (float)totalFrames, 0f, 1f);
        }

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