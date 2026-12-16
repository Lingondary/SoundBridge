# SoundBridge

SoundBridge is a Windows desktop application for routing system audio from one playback device to multiple playback devices simultaneously.

It captures audio from a selected Windows playback endpoint using WASAPI loopback and distributes the audio to the selected output devices. SoundBridge works with system audio and does not capture individual applications.

## Features

- Route audio from one Windows playback device to multiple output devices at the same time.
- Add and remove output devices independently.
- Control the volume and mute state of each output separately.
- Prevent selecting the source device as an output and block duplicate output routes.
- Display the status of each output, including its audio queue and playback latency.
- Continue playback through working outputs if another output encounters an error.
- Refresh the available device list while preserving valid output selections.
- Switch between dark and light themes.
- Minimize the application to the system tray.

Volume and mute controls are applied independently by SoundBridge to each output stream. They do not change the Windows system volume.

## Audio routing

SoundBridge uses WASAPI loopback capture to receive audio rendered by the selected Windows playback endpoint. Each output device has its own playback stream and audio queue, allowing its volume, mute state, and playback status to be managed independently.

The application requests low-latency audio operation where supported by the device and Windows audio stack. Actual latency depends on the selected devices, their drivers, and the Windows audio engine.
