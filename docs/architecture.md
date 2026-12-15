# AudioStreamer architecture

## Design goals
- Route one audio source to multiple playback endpoints.
- Keep each destination independent so that volume, buffering, and latency can be controlled separately.
- Keep audio processing away from the WPF UI thread.
- Make unsupported operating-system capabilities explicit instead of silently degrading.

## Components

### Presentation
WPF views and view models are responsible for device selection, routing configuration, status, and user controls. They must not own audio capture or playback resources.

### Device discovery
The playback device catalog uses NAudio.Wasapi and Windows Core Audio endpoint enumeration. It returns endpoint IDs, friendly names, and default-device state rather than retaining COM endpoint objects. Discovery runs away from the WPF UI thread.

Only active render endpoints are listed. The multimedia default endpoint is marked as the default device. The selected source endpoint is excluded from destination selection to prevent a feedback loop.

### Capture
- System-wide capture uses WASAPI loopback on the selected render endpoint through NAudio 3's WasapiRecorderBuilder.
- Capture requests a 10 ms WASAPI loopback buffer. Capture packets are copied into a bounded audio ring buffer on the recorder callback; the callback does not touch WPF controls or retain the callback-scoped buffer.
- The capture format is taken directly from the recorder's negotiated WaveFormat.
- The recorder owns its endpoint client for the duration of capture and is disposed before its MMDevice and enumerator.
- Per-application capture: a process-scoped capture provider. The provider must report whether the current Windows version supports the selected implementation.

### Routing engine
The current vertical slice connects one loopback source to exactly one output endpoint. The routing service owns capture, buffering, playback, lifecycle, and error propagation.

The ring buffer enforces a 60 ms maximum queued-audio budget, with additional physical capacity reserved for packet writes. When the queue budget is exceeded it discards the oldest complete audio frames, keeping the newest audio and preventing transient scheduling stalls from becoming persistent latency. On underrun it supplies silence while keeping the playback stream alive. The consumed-byte counter measures audio data removed from the ring buffer, not hardware-confirmed rendered bytes.

### Destination pipeline
- Playback uses NAudio 3's WasapiPlayer in shared mode, requests a 20 ms latency and IAudioClient3 low-latency mode when the endpoint and sample rate permit it, and uses MMCSS "Pro Audio" priority. The service reports whether IAudioClient3 low-latency mode was actually activated; otherwise it falls back to standard shared mode.
- Shared-mode Windows audio engine format adaptation is used for the selected output endpoint.
- Each future output will have its own playback client and ring buffer, with format conversion/resampling where required, volume control, and latency/drift monitoring.

## Important constraints
- A loopback source must not also be selected as its own destination.
- The current UI permits exactly one destination while the single-output path is being verified.
- Audio callbacks must remain lightweight and must not block on UI work.
- Capture and playback formats may differ; shared-mode engine conversion is relied on for the current path. Sample-rate conversion and explicit drift correction remain future work.
- Process Loopback Capture is not available on Windows 10 build 19045. Per-application mode must remain unavailable until a compatible implementation is selected and tested.

## Implementation stages
1. WPF executable shell and repository structure.
2. Playback endpoint discovery and selection.
3. System-wide loopback capture and capture-stream verification.
4. Single-destination playback with bounded buffering and stream status.
5. Multiple destinations with independent buffering, volume, and drift handling.
6. Per-application capture compatibility investigation and implementation.
7. Latency, recovery, and end-to-end testing.
