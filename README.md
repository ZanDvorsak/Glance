# Glance

A modern LCD customizer for small USB displays that use the AX206-style protocol
(USB ID `1908:0102`, 480×320). Design your own screens with live hardware data, backgrounds, gauges, graphs and pages,
and keep them on the display, on your desktop as a widget, or full screen on a monitor.

> Status: early. Windows only. Works with or without the USB display. New here? Read the [tutorial](docs/TUTORIAL.md) (with screenshots).

![Glance editor](docs/images/03-editor.png)

## What it does

- **Editor** (Avalonia): live preview framed like the screen it is for, drag and resize, undo/redo, pages, size presets
  (LCDs, HD, your own monitors), a sensor picker with live values, a preview window. Follows Windows' light or dark mode and accent colour.
- **Show on**: buttons at the top of the editor turn the outputs on and off and set them up: the **USB display**, a **desktop widget**
  (on the desktop, a normal window or always on top; click-through) and **full screen** (on a monitor you pick, or in a window;
  F11 switches, Esc closes). **Show edits live** shows unsaved changes on them while you edit.
- **No USB display? Glance works without one.** Choose "I don't have a Glance USB display" in the setup check and use the desktop
  widget or full screen. With **No background**, the desktop widget shows only your widgets over the desktop.
- **Widgets**: text, sensor values, clock, bars, gauges, history graphs, pictures, GIFs, video (needs FFmpeg), panels. Colour thresholds.
- **Sensors**: everything LibreHardwareMonitor can read (CPU, GPU, motherboard, fans, voltages, drives), plus drive space. Searchable by group and type.
- **Starter themes and premade widgets**: five ready-made themes (minimal, dashboard, gaming, a two-page overview, desk clock) and a gallery of about 30 cards, gauges, rings and graphs that bind to your own sensors.
- **AIDA64 import**: loads `.axlcd` themes with a preview, maps their items to your sensors.
- **Sharing**: export a theme as one `.glance` file (pictures, videos and fonts included) and open it on another PC.
- **Tray app**: keeps your saved theme on the USB display, the desktop widget and full screen without the editor, rotates pages,
  reloads when you save, blanks the USB display on exit.
- **Glance service** (Windows service): owns the display and reads all sensors, also before anyone signs in; turns the display
  off when Windows shuts down or sleeps. It never opens your themes: your own tray app or editor draws them and sends finished frames.

## Requirements

- Windows 10/11, .NET 10 SDK (to build; the installer and the self-contained zip need no .NET on the PC)
- The display must use the **libusb-win32** driver (install it with [Zadig](https://zadig.akeo.ie/), choose `libusb-win32`)
- [PawnIO](https://pawnio.eu/) for CPU and motherboard sensors (LibreHardwareMonitor needs it)
- Optional: FFmpeg for video backgrounds. A per-user install is enough (**Install FFmpeg** in Setup check, or
  `winget install Gyan.FFmpeg`): video is decoded by your own tray app and editor, never by the service.

## Install

Use the installer (`Glance-Setup-<version>.exe`). It puts Glance in Program Files, installs the **Glance service** (it starts with
Windows and is the only part with administrator rights) and starts the tray app when you sign in. Upgrading from 0.1 closes the old
elevated runner and removes its "start at sign-in" task.

The zip (`Glance-<version>-win-x64.zip`, no .NET needed) is a portable copy without the service: unzip it and run `Glance.App.exe` or
`Glance.Runner.exe`. Both run with your normal rights and drive the display directly, with the basic sensors only (no CPU temperatures,
fans or voltages). Glance no longer has an elevated mode.

## Build and run

```powershell
cd src
dotnet build Glance.sln -c Release
```

Run `Glance.Runner` (the tray app) and `Glance.App` (the editor) from their `bin\Release` folders. Without the service they use the
basic sensors. In a Debug build, `Glance.Service.exe --console` runs the service code in a console (from an elevated prompt) for
development; the installer is the normal way to set it up.

## Tests

```powershell
dotnet test src/Glance.Tests -c Release
```

About 1300 unit tests cover the logic that does not need the display or an installed service. They also run on GitHub for every push.

## Package and installer

```powershell
.\build\publish.ps1                      # dist\Glance and a self-contained zip (~175 MB folder, ~70 MB zip)
.\build\publish.ps1 -FrameworkDependent  # much smaller; needs the .NET 10 Desktop Runtime on the target PC
.\build\make-installer.ps1               # dist\Glance-Setup-<version>.exe (needs Inno Setup 6)
```

Bump the version in `src/Directory.Build.props` for a release. The editor, the tray app and the service live side by side in one
folder and find each other there.

## Layout

| Folder | Purpose |
|---|---|
| `src/Glance.Core` | Display driver, renderer, themes, sensors, presets, importer, service rules |
| `src/Glance.App` | Avalonia editor |
| `src/Glance.Runner` | Tray app (normal user rights): draws your theme, sends it to the service, and shows the desktop widget and full screen |
| `src/Glance.Service` | Windows service (LocalSystem): owns the display, reads the sensors |
| `src/Glance.Tests` | Unit tests |
| `src/Glance.Demo`, `src/UsbProbe` | Small diagnostic tools, not shipped |
| `build/` | Publish and installer scripts |
| `installer/` | Inno Setup definition |
| `assets/` | Application icon |
| `docs/TUTORIAL.md` | The tutorial, with screenshots in `docs/images/` |
| `docs/PROTOCOL.md` | The display's USB protocol, reverse-engineered from a capture |
| `docs/WALKTHROUGH.md` | A walkthrough of how the code works and why |
| `AGENTS.md` | Notes for AI coding agents working on this repo |
| `LICENSE`, `THIRD-PARTY-NOTICES.txt`, `licenses/` | Glance's licence, and the notices and licences of the third-party software in the package |

## Licence

Copyright (C) 2026 Žan Dvoršak

Glance is free software: you can redistribute it and/or modify it under the terms of the GNU General Public License as
published by the Free Software Foundation, either version 3 of the License, or (at your option) any later version.

Glance is distributed in the hope that it will be useful, but WITHOUT ANY WARRANTY; without even the implied warranty of
MERCHANTABILITY or FITNESS FOR A PARTICULAR PURPOSE. See the GNU General Public License in [`LICENSE`](LICENSE) for more details.

The installer and zip also contain third-party libraries under their own licences (MIT, MPL-2.0, Apache-2.0, BSD and the
SIL Open Font License); see [`THIRD-PARTY-NOTICES.txt`](THIRD-PARTY-NOTICES.txt).
