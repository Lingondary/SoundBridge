# AudioStreamer architecture

## Design goals
- Route one system-wide audio source to multiple playback endpoints simultaneously.
- Give each destination an independent playback client and bounded queue.
- Keep audio processing away from the WPF UI thread.
- Keep one failed destination from stopping healthy destinations.

## Components

### Presentation
The WPF window presents one source-device selector on the left and a dynamic list of output-device rows on the right. Users can add and remove rows. Each row selects one render endpoint. Duplicate destinations and selecting the source as a destination are rejected before streaming starts.

### Device discovery
The playback device catalog uses NAudio.Wasapi and Windows Core Audio endpoint enumeration. It returns endpoint IDs, friendly names, and default-device state rather than retaining COM endpoint objects. Discovery runs away from the WPF UI thread. Only active render endpoints are listed.

### Capture
- System-wide capture uses one WASAPI loopback capture on the selected render endpoint through NAudio 3's WasapiRecorderBuilder.
- Capture requests a 10 ms WASAPI loopback buffer.
- Captured packets are fanned out to each active destination's independent bounded ring buffer.
- The capture format is taken from the recorder's negotiated WaveFormat.

### Routing and destination playback
- The routing service owns one capture recorder and one output session per selected destination.
- Each output session owns its own MMDevice, WasapiPlayer, and ring buffer.
- Each queue enforces a 60 ms maximum queued-audio budget. On overflow it discards the oldest complete audio frames, preserving the newest audio.
- Each player requests shared mode, 20 ms latency, IAudioClient3 low-latency mode when supported, and MMCSS "Pro Audio" priority.
- A playback failure is reported against its destination. Other output sessions continue consuming the shared capture stream.
- The WPF status line reports active output count and per-device queue/playback latency.

### Format and clock behavior
The capture format is supplied to each shared-mode player. Windows shared-mode audio processing may perform endpoint format adaptation. Different hardware clocks can still cause queue drift across longer sessions; the bounded queue prevents unbounded latency growth, but explicit adaptive resampling and clock-drift correction remain future work and must be validated with long-duration multi-device tests.

## Important constraints
- The source endpoint cannot also be an output.
- A destination endpoint may only be selected once.
- Starting a route is transactional: if one selected output cannot initialize, all partially initialized sessions are disposed and capture does not continue.
- Process Loopback Capture is not available on the target Windows 10 build 19045; per-application mode is not part of this UI.

## Implementation stages
1. WPF shell and endpoint discovery.
2. System-wide loopback capture and stream verification.
3. Single-output playback with bounded buffering.
4. Multi-output fan-out with per-destination playback clients and queues.
5. Long-duration synchronization, drift correction, and device hot-unplug testing.
