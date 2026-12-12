# Display

Brightness, resolution, size, refresh rate and accurate colour for every display, on macOS and Windows. Display is one small panel in the menu bar or the notification area. It's free, with no account and no network access.

## What it does

- **Brightness:** a slider for each display. A small mark under it shows the level that suits the time of day: 80% by day, 50% in the evening, 30% at night, following sunrise and sunset where your time zone is. Brightness changes only when you move it, unless you turn on **Brightness by time of day** in Settings: then, when each of those starts, the app moves every display to that level once, and a level you set after that stays until the next one starts.
  - Monitors use their own backlight setting over DDC/CI.
  - On a Mac, a monitor that doesn't answer DDC (common over HDMI) is dimmed in software instead. That can only make the picture darker, and it's undone when the app quits.
- **Size:** how big everything looks, on a slider from larger text to more space.
  - On a Mac these are the HiDPI sizes: 2048 × 1152 HiDPI on a 1440p monitor, drawn at 4096 × 2304 for sharp text.
  - On Windows this is the display scale: 2560 × 1440 at 125% looks like 2048 × 1152.
- **Resolution and refresh rate:** what the display is sent. Both are lists. A variable rate comes first when the display has one: **ProMotion** on a MacBook Pro, **Variable** (Adaptive-Sync) on a Mac monitor, **Dynamic** on Windows 11. Each change waits 15 seconds for **Keep**, then goes back by itself, so a mode the display can't show fixes itself.
- **Accurate colour:** every display reports its real red, green, blue and white in its EDID. The app sets a profile made from those numbers as the display's profile, and the system converts every app's colours to it.
- **Built-in display:** one switch turns a laptop's own screen off while a monitor is connected. It comes back on as soon as the last monitor is unplugged, even if something else turned it off, and when you switch it off and when the app quits.
- **Restore after reconnect:** puts back size, resolution, refresh rate and colour when a display reconnects, and when you sign in.
- **Start at login:** Open at Login on macOS, Start with Windows on Windows.

Both versions have the same panel: a tab per display, then Brightness, Size, Resolution, Refresh rate, Accurate colour and, for a laptop, the built-in display. It shows each control's name and value and little else; hover over a control for its explanation. Each version uses its own system's controls and wording.

## How each system does it

| | macOS | Windows |
|---|---|---|
| Panel | Menu bar extra (SwiftUI) | Notification-area flyout (WinUI 3) |
| Brightness | Built-in: DisplayServices. Monitors: DDC/CI over IOAVService, or software dimming (gamma) when the monitor doesn't answer | Built-in: WMI (`WmiMonitorBrightnessMethods`). Monitors: DDC/CI (`SetMonitorBrightness`) |
| Size | HiDPI modes, from the list System Settings uses (MonitorPanel) | Display scale (`DisplayConfigSetDeviceInfo`) |
| Resolution and refresh rate | MonitorPanel, with CoreGraphics as a fallback | `ChangeDisplaySettingsEx`; Dynamic refresh rate through `SetDisplayConfig` |
| Accurate colour | macOS's own EDID profile, kept assigned through ColorSync | The same profile built by the app, installed and made the default; automatic colour management converts every app |
| Built-in display | `CGSConfigureDisplayEnabled` | `SetDisplayConfig`, the same switch as Win+P |
| Settings file | `~/Library/Application Support/Display/config.json` | `%APPDATA%\Display\settings.json` |

[docs/SPEC.md](docs/SPEC.md) has every behaviour and API in detail.

## Requirements

- **macOS:** macOS 14 Sonoma or later. Building needs Xcode 26, because the app icon is an Icon Composer file.
- **Windows:** Windows 10 version 2004 or later, x64 or ARM64.
  - Colour correction in every app needs Windows 11 24H2 or later.
  - On older versions, only colour-managed apps such as Photoshop and browsers use the profile.

## Build and run

### macOS

1. Open `macos/OpenDisplay.xcodeproj`.
2. Run. Builds are signed ad hoc, so you don't need to choose a team.

```bash
cd macos && swift test
```

### Windows

Open `windows/OpenDisplay.sln` in Visual Studio 2022 with the *WinUI application development* workload, choose **x64** or **ARM64**, and run **OpenDisplay**.

Or build from the command line with the .NET 8 SDK:

```bash
dotnet publish windows/src/OpenDisplay/OpenDisplay.csproj -c Release -r win-x64 -p:Platform=x64 --self-contained -o out
```

`out\Display.exe` runs without installing anything.

The shared logic (EDID, colour profile, modes, settings, sunrise and sunset) builds and tests on any system:

```bash
dotnet test windows/tests/OpenDisplay.Core.Tests
```

Every push also builds both Windows versions on GitHub Actions. Download them from the run's **Artifacts**.

**First run on Windows:**
- Windows 11 puts new icons under the **^** in the taskbar. Drag Display's icon onto the taskbar to keep it in view.
- Starting `Display.exe` again opens the panel.
- Setting up accurate colour for a display may ask for permission once, because the profile goes into Windows' colour folder.

### Self-test

Both apps can check what they see without changing anything:

```bash
"/Applications/Display.app/Contents/MacOS/Display" --selftest
```

```bash
Display.exe --selftest
```

The Windows report also goes to `%LOCALAPPDATA%\Display\self-test.txt`, next to `log.txt`.

## Status

- **macOS:** tested on an Apple silicon Mac with an ASUS VG27AQE5A monitor (2560 × 1440, 144 Hz) over HDMI and the built-in display. Over that HDMI port the monitor doesn't answer DDC, so its brightness is dimmed in software.
- **Windows:** the shared logic has unit tests. The app hasn't been run on a real PC yet.

## Repository

```
macos/      the Mac app (Xcode project) and its logic tests (Swift package)
windows/    the Windows app (WinUI 3), its core library and tests (.NET 8)
  tools/    make_icons.py draws the Windows icons from the Mac icon's geometry
docs/       SPEC.md: each behaviour and the API behind it on both systems
```
