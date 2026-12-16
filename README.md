# SoundBridge

SoundBridge is a Windows desktop application for routing audio from one source to multiple playback devices.

## Requirements
- Windows 10 or later
- Visual Studio 2026 with the .NET desktop development workload
- .NET 10 SDK

## Build
Open `AudioStreamer.slnx` in Visual Studio and build the solution. The application executable is produced as `SoundBridge.exe`.

## Current implementation
- WPF application shell.
- WASAPI playback endpoint discovery using NAudio.Wasapi.
- Source playback-device selection.
- Multiple output-device selection UI.
- The selected source is excluded from destinations to prevent feedback loops.

Audio capture, routing, and playback are not implemented yet.

## Operating-system compatibility
The native Windows Process Loopback Capture API is not available on Windows 10 build 19045. Per-application capture remains disabled until a compatible implementation is selected and tested.
