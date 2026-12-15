# AudioStreamer

Windows desktop application for routing audio from one playback source to multiple output devices.

## Current status

The repository currently contains the initial WPF application shell. Audio capture and playback are not implemented yet.

## Requirements

- Windows 10 or later
- .NET 10 SDK
- Visual Studio 2026 with the .NET desktop development workload

## Build

Open `AudioStreamer.slnx` in Visual Studio and build the solution, or run:

```powershell
dotnet build .\AudioStreamer.slnx
```

## Planned modes

- **System-wide** — capture audio rendered to a selected playback endpoint and forward it to multiple output devices.
- **Per-application** — capture audio belonging to a selected process. Availability depends on the Windows version and the capture implementation.

## Compatibility note

The native Windows Process Loopback Capture API is not available on Windows 10 build 19045. System-wide capture can be developed independently; per-application capture requires a compatible implementation or a newer Windows version.
