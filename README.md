# SoundBridge

**SoundBridge 1.0** is a Windows desktop audio-routing application that captures audio from one Windows playback device and streams it to multiple playback devices simultaneously.

It routes **system audio from a playback endpoint**. It does not capture individual applications.

## Current release

- **Application version:** 1.0 (file/assembly version 1.0.0)
- **Platform:** Windows 10 / Windows 11, x64
- **Release formats:** single-file executable, available as framework-dependent or self-contained
- **Executable:** `SoundBridge.exe`

The application displays its current version in the window title bar.

## Features

- Select a Windows playback endpoint as the audio source using WASAPI loopback capture.
- Stream the source audio to multiple playback endpoints simultaneously.
- Add and remove output routes independently.
- Set an independent volume level (0–100%) and mute state for every output.
- Prevent selecting the source endpoint as an output and block duplicate output routes.
- Preserve selected output devices when the device list is refreshed, provided those devices remain available.
- Show output status, queue depth, and playback latency.
- Use WASAPI shared-mode playback, requesting low-latency initialization where the endpoint and Windows audio stack support it.
- Continue routing to working outputs if an individual output encounters an error; report output failures separately.
- Switch between dark and light themes.
- Minimize to the system tray and restore or exit from the tray icon.

Per-output volume and mute are applied by SoundBridge in its audio pipeline. They do not change the Windows system volume for the device.

## Download and deployment

The 1.0 release is available in two Windows x64 single-file builds:

| Build | Approximate size | Runtime requirement |
|---|---:|---|
| Framework-dependent | 1.43 MB | Requires **.NET 10 Desktop Runtime (x64)** |
| Self-contained, compressed | 72.36 MB | No separate .NET installation required |

Both builds produce `SoundBridge.exe`. The framework-dependent build is the compact option for systems that already have the required runtime. The self-contained build includes the .NET runtime and is intended for systems without it.

The published builds have been built and functionally tested.

## Requirements

### To run

- Windows 10 or Windows 11, x64.
- For the framework-dependent build: .NET 10 Desktop Runtime (x64).
- The self-contained build does not require a separately installed .NET runtime.

### To build from source

- .NET 10 SDK.
- Visual Studio with the .NET desktop development workload, or the .NET 10 SDK command-line tools.

## Build from source

1. Clone this repository.
2. Open `AudioStreamer.slnx` in Visual Studio.
3. Restore NuGet packages.
4. Build the `AudioStreamer` project in Release configuration.

The project targets `net10.0-windows`. The executable and product name are `SoundBridge`.

## Publish release builds

Run these commands from the `AudioStreamer` project directory (the directory containing `AudioStreamer.csproj`).

**Compact framework-dependent build:**

```powershell
dotnet publish .\AudioStreamer.csproj -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:DebugType=None -p:DebugSymbols=false -o .\publish-framework-dependent
```

Output: `publish-framework-dependent\SoundBridge.exe`

**Self-contained compressed build:**

```powershell
dotnet publish .\AudioStreamer.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:EnableCompressionInSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:DebugType=None -p:DebugSymbols=false -o .\publish-compressed
```

Output: `publish-compressed\SoundBridge.exe`

Native components may be extracted to a temporary directory when the application runs; this is normal for single-file .NET deployment.

## Scope and limitations

- The source is a Windows playback endpoint captured with WASAPI loopback. SoundBridge captures the audio rendered by that endpoint, not audio from one selected application.
- Outputs must be available Windows playback endpoints. An output can fail to initialize if its driver or supported audio format is incompatible; failures are reported per output.
- Per-output volume and mute support PCM 8/16/24/32-bit and IEEE Float 32-bit audio. Unsupported source formats are rejected at startup rather than silently bypassing volume and mute.
- Low latency is requested where supported. Actual latency depends on the endpoint, driver, and Windows audio engine.
- SoundBridge currently has no installer, automatic updater, automatic startup option, or code-signing certificate.
- User settings are not persisted between application launches.

## License

SoundBridge is distributed under the **MIT License**. You may use, copy, modify, merge, publish, distribute, sublicense, and sell copies of the software, subject to the conditions in the [LICENSE](LICENSE) file.

The MIT License applies to this repository's code. Third-party dependencies and included components remain subject to their own licenses and notices.
