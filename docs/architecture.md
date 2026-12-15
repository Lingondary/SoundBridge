# AudioStreamer architecture

## Design goals

- Route one audio source to multiple playback endpoints.
- Keep each destination independent so that volume, buffering, and latency can be controlled separately.
- Keep audio processing away from the WPF UI thread.
- Make unsupported operating-system capabilities explicit instead of silently degrading.

## Planned components

### Presentation

WPF views and view models are responsible for device selection, routing configuration, status, and user controls. They must not own audio capture or playback resources.

### Device discovery

A device catalog will enumerate playback endpoints and expose stable endpoint identifiers, friendly names, default-device state, and availability.

### Capture

- System-wide capture: WASAPI loopback capture from a selected playback endpoint.
- Per-application capture: a process-scoped capture provider. The provider must report whether the current Windows version supports the selected implementation.

### Routing engine

The routing engine receives captured audio and distributes it to independent destination pipelines. It owns lifecycle, cancellation, error propagation, and routing state.

### Destination pipeline

Each output has its own playback client, buffer, format conversion/resampling stage where required, volume control, and latency/drift monitoring.

## Important constraints

- A loopback source must not also be selected as its own destination. Doing so can create an audio feedback loop.
- Audio callbacks must remain lightweight and must not block on UI work.
- Capture and playback formats may differ; format conversion must be explicit.
- Process Loopback Capture is not available on Windows 10 build 19045. Per-application mode must remain unavailable until a compatible implementation is selected and tested.

## Implementation stages

1. WPF executable shell and repository structure.
2. Playback endpoint discovery and selection.
3. System-wide loopback capture and single-destination playback.
4. Multiple destinations with independent buffering and volume.
5. Per-application capture compatibility investigation and implementation.
6. Latency, drift, recovery, and end-to-end testing.
