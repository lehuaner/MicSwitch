# MicSwitch desktop fork

This repository is a personal, experimental fork of
[iXab3r/MicSwitch](https://github.com/iXab3r/MicSwitch). It is not an official
upstream release.

The upstream project does not publish a license file. The original code and
assets remain copyright their original authors; this fork does not grant any
additional license to reuse or redistribute them. It is published here for
personal use and experimentation. If you need to reuse the code, please contact
the upstream author.

## Changes in this fork

- Simplified Chinese UI and Chinese default labels.
- One compact microphone icon for the corner indicator.
- Real-time microphone level feedback with a green fill and dB readout.
- Tray icon and startup shortcut handling.
- Configurable corner indicator position, size, opacity and position lock.
- Toggle-mute hotkey handling, including `Fn`-style extended keys.
- Replaced mute/unmute notification sounds.
- Removed the built-in update checker for this local build.

## Submodules

The two modified submodules point to public forks:

- `PoeEye` — `lehuaner/PoeEye`, branch `micswitch-fork`
- `PropertyBinder` — `lehuaner/PropertyBinder`, branch `micswitch-fork`

`DeploymentTools` was removed from `.gitmodules` because the upstream
repository is no longer available and the upstream README already recommends
removing it for a source build.

## Build

Requirements: Windows 10/11 and the .NET 6 SDK.

```powershell
git clone --recursive https://github.com/lehuaner/MicSwitch.git
cd MicSwitch
dotnet build Sources/MicSwitch/MicSwitch.csproj -c Release
```

The executable is written to `Sources/bin/MicSwitch.exe`.

## Installer

The Windows installer is built with Inno Setup 6. It bundles a self-contained
`win-x64` .NET 6 runtime, so the target machine does not need a separate .NET
installation.

```powershell
# From the repository root, with Inno Setup 6 installed:
powershell -ExecutionPolicy Bypass -File installer/build-installer.ps1
```

The installer is written to
`artifacts/installer/MicSwitch-Setup-1.0.253-custom-x64.exe`.

