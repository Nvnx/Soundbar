<p align="center">
  <img src="Assets/icon.png" width="88" alt="Soundbar">
</p>

<h1 align="center">Soundbar</h1>

<p align="center">
  A per-app volume mixer that lives in the Windows system tray, in the spirit of EarTrumpet.
</p>

<p align="center">
  <img src="https://img.shields.io/badge/platform-Windows%2010%20%7C%2011-111111?style=flat-square" alt="Windows 10 | 11">
  <img src="https://img.shields.io/badge/.NET-8-111111?style=flat-square" alt=".NET 8">
</p>

## Installing

Download from the [releases page](https://github.com/Nvnx/Soundbar/releases/latest):

- **`Soundbar-Setup.exe`** installs for the current user into `%LOCALAPPDATA%\Programs\Soundbar`, with a Start Menu entry and (ticked by default) "Start Soundbar when I sign in". No admin rights needed. Uninstall from Settings → Apps.
- **`Soundbar.exe`** is the same program as a single portable file. Put it where it will live and run it.

Both include .NET, so nothing else needs installing. Needs Windows 10 version 1809 or later.

## Using it

- **Left-click** the tray icon for the flyout: master volume of the default device plus a named slider for every app playing through it, with live level meters.
- The **headphone** and **microphone** icons in the footer open a picker for the default output and default input device.
- **All devices** expands the flyout to every playback device.
- Under the master volume, the flyout lists every app that made a sound in the last two minutes, on **any** playback device; apps on another device show its name. **All devices** (or **All apps** with one device) shows everything, quiet apps included.
- **Right-click an app → Lock volume** holds it at its level: changes the app (or anything else) makes are put back. Moving its slider in Soundbar moves the lock.
- **Right-click an app → Shortcuts…** sets global volume down / up / mute keys for that app (2 per press, hold to repeat). They work with a full-screen app in front and show a small toast with the new level.
- **Settings → Output devices / Input devices** sets the order devices appear in (flyout, pickers, tray menu) and hides the ones you never use. **Right-click a device → Hide device** does the same from the mixer. The default device always shows, even if hidden.
- **Click an icon** to mute/unmute. **Right-click an app** to move it to another playback device; **right-click a device** to make it the default.
- **Scroll** over the tray icon to change the volume, **middle-click** to mute (each can be turned off in settings).
- **Right-click** the tray icon to switch the default device or open the Windows sound pages and Soundbar's settings.

## Settings

The gear button in the flyout (or **Settings** in the tray menu) swaps the mixer for the settings page.

- Start with Windows
- Scroll on the tray icon to change volume
- Middle-click the tray icon to mute
- **Replace the Windows volume icon** – Windows 11 has no supported way to remove its own speaker icon (the old `HideSCAVolume` policy is ignored on 24H2+), so Soundbar covers it instead: a tiny always-on-top window sits exactly over the built-in icon, painted in the taskbar's colour, showing Soundbar's icon. Soundbar's separate tray icon is withdrawn while the cover is up. It stays directly above the taskbar, so it is only out of sight when the taskbar is (a full-screen app in front, or auto-hide). Nothing inside Explorer is modified.
- **Use the original Windows icon** – Soundbar's icon (tray and cover) is drawn as the stock Windows volume glyph instead of Soundbar's own speaker-and-slider mark, so with the cover on the taskbar looks unchanged.
- Global shortcuts to open the flyout and to mute the default microphone
- **Audio profiles** (off by default) – **Save current as a profile** stores the default output and input device plus every running app's volume and mute, as a named set such as "Gaming" or "Meeting". Switch to one from the **Profile** list in the tray menu, its **Switch** button, or a global shortcut set on its page. Devices that are not connected are left alone. Apps the profile lists that start later get their level too, until another profile is switched to (not kept across restarts). **Save current into it** updates a profile.
- **Device rules** (off by default) – for a chosen playback device, such as headphones: while it is connected it can become the default device, and chosen apps are moved to it (also when they start later). When it is unplugged the moved apps follow the default again and the device that was the default before it comes back. A device already connected when Soundbar starts moves its apps but does not take over as the default.
- **Auto-ducking** (off by default) – while a call app makes sound, other apps drop to a set share of their own volume (or go silent), then come back about a second and a half after it goes quiet. Known call apps (Discord, Teams, Zoom, Slack, Skype, Webex, Mumble, TeamSpeak, Signal, Telegram, WhatsApp) trigger it unless turned off, and more apps can be added. With no **Apps to lower** chosen, every other app is lowered. The drop is applied through each app's channel levels, so the sliders, the Windows mixer and locked volumes do not move.

- **Check for updates** (on by default) – looks for a new release on GitHub 30 seconds after start and then once a day. A copy installed with `Soundbar-Setup.exe` downloads the new setup and runs it silently; the portable `Soundbar.exe` downloads the new exe, swaps it in and restarts. Either download is checked against the SHA-256 checksum GitHub publishes for it, and a build from source opens the release page instead. **Check for updates** in the tray menu or at the bottom of settings checks now.
- **Report a bug** (tray menu, or the bottom of settings) – sends an optional note and email with a log to nvnx.dev: Soundbar and Windows versions, displays, a few settings and the end of `trace.log` and `error.log`. Your user, profile folder and PC names are taken out first, and nothing is sent until you press Send.

Settings are stored in `%AppData%\Soundbar\settings.json`; unexpected errors are logged to `error.log` next to it.

## Build

Requires the .NET 8 SDK on Windows 10/11.

```
dotnet publish -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true -o publish
```

Run `publish\Soundbar.exe`. `.\build.ps1` builds the two release downloads into `dist\` (the self-contained `Soundbar.exe` and `Soundbar-Setup.exe`, which needs Inno Setup 6: `winget install JRSoftware.InnoSetup`). Releases are built by pushing a `vX.Y.Z` tag that matches `<Version>` in `Soundbar.csproj` (see `.github/workflows/release.yml`). On first start it pins its icon to the taskbar (instead of the `^` overflow) and asks once whether to start with Windows.
