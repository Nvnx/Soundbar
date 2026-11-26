# Soundbar

A per-app volume mixer that lives in the Windows system tray, in the spirit of EarTrumpet.

- **Left-click** the tray icon for the flyout: master volume of the default device plus a named slider for every app playing through it, with live level meters.
- The **headphone** and **microphone** icons in the footer open a picker for the default output and default input device.
- **All devices** expands the flyout to every playback device.
- Under the master volume, the flyout lists every app that made a sound in the last two minutes, on **any** playback device; apps on another device show its name. **All devices** (or **All apps** with one device) shows everything, quiet apps included.
- **Right-click an app → Lock volume** holds it at its level: changes the app (or anything else) makes are put back. Moving its slider in Soundbar moves the lock.
- **Right-click an app → Shortcuts…** sets global volume down / up / mute keys for that app (2 per press, hold to repeat). They work with a full-screen app in front and show a small toast with the new level.
- **Settings → Output devices / Input devices** sets the order devices appear in (flyout, pickers, tray menu) and hides the ones you never use. **Right-click a device → Hide device** does the same from the mixer. The default device always shows, even if hidden.
- **Click an icon** to mute/unmute. **Right-click an app** to move it to another playback device; **right-click a device** to make it the default.
- **Scroll** over the tray icon to change the volume, **middle-click** to mute.
- **Right-click** the tray icon to switch the default device or open the Windows sound pages and Soundbar's settings.

## Settings

The gear button in the flyout (or **Settings** in the tray menu) swaps the mixer for the settings page.

- Start with Windows
- Scroll on the tray icon to change volume
- **Replace the Windows volume icon** – Windows 11 has no supported way to remove its own speaker icon (the old `HideSCAVolume` policy is ignored on 24H2+), so Soundbar covers it instead: a tiny always-on-top window sits exactly over the built-in icon, painted in the taskbar's colour, showing Soundbar's icon. Soundbar's separate tray icon is withdrawn while the cover is up. It stays directly above the taskbar, so it is only out of sight when the taskbar is (a full-screen app in front, or auto-hide). Nothing inside Explorer is modified.
- **Use the original Windows icon** – Soundbar's icon (tray and cover) is drawn as the stock Windows volume glyph instead of Soundbar's own speaker-and-slider mark, so with the cover on the taskbar looks unchanged.
- Global shortcuts to open the flyout and to mute the default microphone

Settings are stored in `%AppData%\Soundbar\settings.json`; unexpected errors are logged to `error.log` next to it.

## Build

Requires the .NET 8 SDK on Windows 10/11.

```
dotnet publish -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true -o publish
```

Run `publish\Soundbar.exe`. On first start it pins its icon to the taskbar (instead of the `^` overflow) and asks once whether to start with Windows.
