<p align="center">
  <img src="Assets/icon.png" width="88" alt="Soundbar">
</p>

<h1 align="center">Soundbar</h1>

<p align="center">
  A volume slider for every app, right in the Windows tray.
</p>

<p align="center">
  <img src="https://img.shields.io/badge/platform-Windows%2010%20%7C%2011-111111?style=flat-square" alt="Windows 10 | 11">
  <img src="https://img.shields.io/badge/.NET-8-111111?style=flat-square" alt=".NET 8">
</p>

## Getting started

Download from the [latest release](https://github.com/Nvnx/Soundbar/releases/latest). You need Windows 10 version 1809 or later.

- **`Soundbar-Setup.exe`** installs it for your account, no admin rights needed. Remove it from **Settings > Apps**.
- **`Soundbar.exe`** is the portable version.

## Using it

- **Left-click** the tray icon for the mixer: the master volume, then a slider and level meter for every app making sound.
- **Click an icon** to mute. **Scroll** over the tray icon to change the volume, **middle-click** to mute.
- **Right-click an app** to lock its volume, give it volume shortcuts, or move it to another device.
- **Right-click a device** to make it the default or hide it. The footer buttons switch your output and microphone.
- **All devices** shows every playback device and every app, quiet ones included.

## Settings

Open them with the gear in the mixer or **Settings** in the tray menu.

- **Replace the Windows volume icon** puts Soundbar's icon where the Windows speaker icon is, optionally drawn like the original.
- **Audio profiles** save your devices and app volumes as a set, like "Gaming" or "Meeting", to switch to from the tray or a shortcut.
- **Device rules** make a device, such as headphones, the default when it's plugged in and move chosen apps to it.
- **Auto-ducking** lowers other apps while a call app like Discord, Teams or Zoom is talking.
- Shortcuts to open the mixer and to mute your microphone, and start with Windows.

Soundbar checks for updates once a day. **Report a bug** is in the tray menu. Settings are kept in `%AppData%\Soundbar`.

## Building it yourself

Needs the .NET 8 SDK. `dotnet run` runs it, and `.\build.ps1` builds both downloads into `dist` (the setup needs Inno Setup 6).
