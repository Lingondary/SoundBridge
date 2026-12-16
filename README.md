# SoundBridge

SoundBridge is a lightweight Windows desktop application that captures audio from one Windows playback device and streams it to multiple playback devices at the same time.

It is designed for **system audio routing between playback devices**. It does not capture individual applications.

## Features

- Select one active Windows playback device as the audio source.
- Stream the source audio to multiple playback devices simultaneously.
- Add and remove output routes independently.
- Set a separate output volume (0–100%) and mute state for each destination.
- Prevent selecting the source device as an output and reject duplicate destinations.
- Preserve selected output devices when the device list is refreshed, where those devices are still available.
- Display per-output queue depth and playback latency.
- Use WASAPI shared-mode playback, with low-latency initialization when the endpoint and Windows audio stack support it.
- Dark and light themes.
- Minimize to the Windows notification area (system tray).

Per-output volume and mute are applied inside SoundBridge. They do not change the Windows system volume for the device.

## Requirements

- Windows 10 or Windows 11 (64-bit recommended).
- .NET 10 SDK to build from source.
- Visual Studio 2026 with the .NET desktop development workload, or the .NET 10 SDK and command-line tools.

The published self-contained application includes the .NET runtime and does not require users to install .NET separately.

## Build from source

1. Clone this repository.
2. Open `AudioStreamer.slnx` in Visual Studio.
3. Restore NuGet packages.
4. Build the `AudioStreamer` project in Release configuration.

The application assembly is named `SoundBridge.exe`.

## Publish a single-file application

From the repository root, run:

```powershell
dotnet publish .\AudioStreamer\AudioStreamer.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true
```

The publish output is written to:

```
AudioStreamer\bin\Release\net10.0-windows\win-x64\publish\
```

Distribute `SoundBridge.exe` from that folder. Keep the other publish files if any are present; a single-file publish is intended to bundle the application and runtime, but the output folder should be checked after publishing rather than assuming it contains only one file.

## Scope and limitations

- The source is a Windows playback endpoint, captured using WASAPI loopback. This captures the audio rendered by that endpoint, not audio from one selected application.
- All destinations must be active Windows playback endpoints. A destination may fail to start if its driver or audio format is incompatible; the application reports output failures separately.
- Low-latency playback is requested where supported. Actual latency depends on the endpoint, driver, and Windows audio engine.
- SoundBridge currently has no installer, automatic updater, automatic startup option, or code-signing certificate.
- User settings are not currently persisted between application launches.

## License

No license has been declared yet. Until a license is added to this repository, do not assume that the source code is licensed for redistribution or modification.
