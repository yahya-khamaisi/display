# Open Display: behaviour spec

Each feature, how it behaves on both systems, and the API behind it. The two versions share behaviour, wording and settings keys; the logic is written twice (`macos/OpenDisplay/Logic`, `windows/src/OpenDisplay.Core`) and tested on both sides with the same real monitor data.

## 1. Features

| Feature | Behaviour | macOS | Windows |
|---|---|---|---|
| Display list | Built-in first, then monitors. The built-in keeps its tab while it's off. Updates on every change, acting once a burst of changes has settled (about half a second). | `CGGetActiveDisplayList`, `CGDisplayRegisterReconfigurationCallback` | `QueryDisplayConfig`; `WM_DISPLAYCHANGE` and resume from sleep, heard by the tray icon's window |
| Display identity | Settings are kept per display under an id that survives reconnects and restarts. | `CGDisplayCreateUUIDFromDisplayID` | Monitor device instance from `DISPLAYCONFIG_TARGET_DEVICE_NAME.monitorDevicePath` |
| Brightness | A slider per display, 0–100%. Monitors keep their own setting; a software-dimmed monitor's level is saved and put back. Hidden when a display has no way to change it. | Built-in: DisplayServices (private, looked up at run time). Monitors: DDC/CI VCP 0x10 over `IOAVServiceWriteI2C`/`ReadI2C` (Apple silicon), matched to displays through the IORegistry. A monitor that doesn't answer gets software dimming: its gamma table scaled to 15–100% | Built-in: WMI `WmiMonitorBrightness` / `WmiMonitorBrightnessMethods`. Monitors: dxva2 `GetMonitorBrightness`/`SetMonitorBrightness` on the display's physical monitor |
| Suggested brightness | A mark under the Brightness slider: 80% from sunrise to sunset, 50% from sunset to 10 PM (at least an hour), 30% at night. Sunrise and sunset come from the sunrise equation at the time zone's main city in the tz database's `zone.tab`, so no location access is needed; without a place it goes by the clock (day 7 AM–5 PM). Only a mark: nothing changes brightness except the slider. | `/usr/share/zoneinfo/zone.tab` | `zone.tab` embedded in the core library; Windows zone ids converted with `TimeZoneInfo.TryConvertWindowsIdToIanaId` |
| Size | A slider from larger text (big A) to more space (small A). Only sizes with the panel's shape (the native aspect ratio) are offered, so 4:3 sizes don't crowd out 16:9 ones. | HiDPI and 1× modes from MonitorPanel, which lists every size System Settings shows; CoreGraphics drops some HiDPI sizes once you leave them | Display scale steps (100–500%) relative to Windows' recommended step: `DisplayConfigGet/SetDeviceInfo` types −3 and −4 (undocumented, what Settings uses) |
| Resolution | What the display is sent. Native first, marked "(native)". A non-native resolution is noted as soft. | MonitorPanel `setModeNumber:` | `EnumDisplaySettings`, `ChangeDisplaySettingsEx` (24-bit or deeper, no interlaced modes) |
| Refresh rate | Rates offered at the current resolution, lowest first. Changing resolution keeps the rate when it can, otherwise picks the highest. | same | same |
| Keep or Revert | Resolution and refresh changes wait 15 s for Keep, then revert. Enter keeps. A change Open Display made itself is never mistaken for a reconnect for 4 s. | — | — (Escape reverts; the panel stays open until it's settled) |
| Accurate colour | A display profile made from the display's EDID (primaries, white point, gamma) is assigned, and the system converts every app's colours to it. Holding Compare shows uncorrected colours. On by default. | macOS builds that profile itself (the "factory" profile); Open Display keeps it assigned and clears other overrides through `ColorSyncDeviceSetCustomProfiles` | Open Display builds the same ICC v2 matrix/TRC profile (primaries adapted to D50 with Bradford), installs it (`InstallColorProfile`, one permission prompt if the colour folder needs it), makes it the default (`ColorProfileAddDisplayAssociation`, or the `Wcs*` calls on older Windows 10) and turns on automatic colour management (`DisplayConfigSetDeviceInfo` type 17, Windows 11 24H2+) |
| Built-in display | A switch, plus "Turn off when a monitor connects". Never switches off the only screen. Switching it on by hand while a monitor is connected holds until the set of monitors changes. Open Display turns back on what it turned off when the monitor is unplugged and when it quits. | `CGSConfigureDisplayEnabled` (SkyLight, private, looked up at run time); lid state from IOKit | `SetDisplayConfig` with `SDC_TOPOLOGY_EXTERNAL` / `SDC_TOPOLOGY_EXTEND`, as Win+P does |
| Restore after reconnect | When a display arrives, its saved resolution, refresh rate, size and colour are put back. | — | — |
| Start at login | | `SMAppService.mainApp` | `HKCU\Software\Microsoft\Windows\CurrentVersion\Run`, started with `--tray` |
| Settings | JSON, written atomically. | `~/Library/Application Support/Open Display/config.json` | `%APPDATA%\Open Display\settings.json` |
| Self-test | `--selftest` lists what the app sees and checks it, changing nothing: modes, profiles, each display's brightness and how it's set, and the time zone's sunrise, sunset and current mark. Exit code 0 when every check passes. | prints to the terminal (`--json` for JSON) | prints to the terminal it was started from and writes `%LOCALAPPDATA%\Open Display\self-test.txt` |

## 2. The panel

One panel, the same on both systems: the name "Open Display", the Keep/Revert banner ("Keep changes?" and the seconds left), a tab per display, then Brightness, Size, Resolution and Refresh rate, Accurate colour (with Compare), and for laptops the built-in display. While the built-in display is off its tab shows only its two switches. A footer of three icons opens the system's display settings, Settings and Quit. Settings is a page inside the panel: start at login and restore after reconnect.

The panel shows as little text as it can: each control's name and value. Explanations are tooltips. The app icon appears only outside the panel (menu bar, Dock, taskbar, notification area).

| | macOS | Windows |
|---|---|---|
| Container | `MenuBarExtra` window, Liquid Glass on macOS 26 | Borderless, always-on-top window with Acrylic, placed by the tray icon inside the work area; hides when it loses focus, like a flyout |
| Controls | Segmented picker, `NSSlider` with tick marks, menu picker, switches | Toolkit `Segmented`, `Slider` with ticks, `ComboBox`, `ToggleSwitch` (refresh rates use a list past five) |
| Wording | Title case (Apple) | Sentence case (Windows) |
| Spacing | 12 pt edge, 8 pt between modules, 12 pt inside, 16 pt corners | Same spacing, 8 px corners (Windows 11 cards) |
| Icon (outside the panel only) | Icon Composer `.icon`, light and dark | `OpenDisplay.ico` (light tile); tray glyph in black or white to match the taskbar |

## 3. Known limits

- **macOS:** MonitorPanel and `CGSConfigureDisplayEnabled` are private. Both are loaded at run time: without MonitorPanel, sizes come from CoreGraphics; without the switch, the built-in controls hide.
- **macOS:** at 60 Hz some monitors offer fewer sizes, so the Size slider can show fewer steps than at their top refresh rate.
- **macOS:** DDC needs Apple silicon, and many Mac HDMI ports don't pass it through (the monitor's replies never change). Those monitors are dimmed in software, which only darkens the picture and doesn't lower the backlight. IOAVService and DisplayServices are private and looked up at run time.
- **Windows:** monitors that don't support DDC/CI have no Brightness slider (there's no software dimming on Windows).
- **Windows:** the display-scale calls are undocumented, but they're what Settings itself uses. When Windows doesn't report a scale, the Size slider hides.
- **Windows:** colour correction for every app needs Windows 11 24H2 or later and a driver that supports it. Otherwise the profile is still the default, and colour-managed apps use it. Type 17 (`SET_WCG_STATE`) comes from the 24H2 SDK headers; Microsoft's page for it is gone, so the app checks support at run time.
- **Windows:** the laptop lid isn't watched. Windows itself handles a closed lid.
