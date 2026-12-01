# Open Display

Resolution, size, refresh rate and accurate colour for every display, on macOS and Windows. Open Display is one small panel in the menu bar or the notification area. It's free, with no account and no network access.

## What it does

- **Size:** how big everything looks, on a slider from *Larger text* to *More space*.
  - On a Mac these are the HiDPI sizes: 2048 × 1152 HiDPI on a 1440p monitor, drawn at 4096 × 2304 for sharp text.
  - On Windows this is the display scale: 2560 × 1440 at 125% looks like 2048 × 1152.
- **Resolution and refresh rate:** what the display is sent. Each change waits 15 seconds for **Keep**, then goes back by itself, so a mode the display can't show fixes itself.
- **Accurate colour:** every display reports its real red, green, blue and white in its EDID. Open Display sets a profile made from those numbers as the display's profile, and the system converts every app's colours to it. **Hold to compare** shows the colours without correction.
- **Built-in display:** switch a laptop's own screen off and on, or have it turn off while a monitor is connected. It always comes back on when the monitor is unplugged or Open Display quits.
- **Restore after reconnect:** puts back size, resolution, refresh rate and colour when a display reconnects.
- **Start at login:** Open at Login on macOS, Start with Windows on Windows.

Both versions have the same panel: a tab per display, then Size, Resolution, Refresh rate, Accurate colour and, for a laptop, the built-in display. Each uses its own system's controls and wording.

## How each system does it

| | macOS | Windows |
|---|---|---|
| Panel | Menu bar extra (SwiftUI) | Notification-area flyout (WinUI 3) |
| Size | HiDPI modes, from the list System Settings uses (MonitorPanel) | Display scale (`DisplayConfigSetDeviceInfo`) |
| Resolution and refresh rate | MonitorPanel, with CoreGraphics as a fallback | `ChangeDisplaySettingsEx` |
| Accurate colour | macOS's own EDID profile, kept assigned through ColorSync | The same profile built by Open Display, installed and made the default; automatic colour management converts every app |
| Built-in display | `CGSConfigureDisplayEnabled` | `SetDisplayConfig`, the same switch as Win+P |
| Settings file | `~/Library/Application Support/Open Display/config.json` | `%APPDATA%\Open Display\settings.json` |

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

`out\OpenDisplay.exe` runs without installing anything.

The shared logic (EDID, colour profile, modes, settings) builds and tests on any system:

```bash
dotnet test windows/tests/OpenDisplay.Core.Tests
```

Every push also builds both Windows versions on GitHub Actions. Download them from the run's **Artifacts**.

**First run on Windows:**
- Windows 11 puts new icons under the **^** in the taskbar. Drag Open Display's icon onto the taskbar to keep it in view.
- Starting `OpenDisplay.exe` again opens the panel.
- Setting up accurate colour for a display may ask for permission once, because the profile goes into Windows' colour folder.

### Self-test

Both apps can check what they see without changing anything:

```bash
"/Applications/Open Display.app/Contents/MacOS/Open Display" --selftest
```

```bash
OpenDisplay.exe --selftest
```

The Windows report also goes to `%LOCALAPPDATA%\Open Display\self-test.txt`, next to `log.txt`.

## Status

- **macOS:** tested on an Apple silicon Mac with an ASUS VG27AQE5A monitor (2560 × 1440, 144 Hz) and the built-in display.
- **Windows:** the shared logic has unit tests. The app hasn't been run on a real PC yet.

## Repository

```
macos/      the Mac app (Xcode project) and its logic tests (Swift package)
windows/    the Windows app (WinUI 3), its core library and tests (.NET 8)
  tools/    make_icons.py draws the Windows icons from the Mac icon's geometry
docs/       SPEC.md: each behaviour and the API behind it on both systems
```
