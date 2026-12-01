import AppKit
import ColorSync
import CoreGraphics

/// Accurate Color on macOS.
///
/// macOS builds a profile for every display from the colour data the display reports
/// about itself (its EDID): the real red, green and blue it can show. ColorSync then
/// converts everything on screen to it. That profile is the "factory" profile. Open Display
/// keeps it assigned, and replaces any other profile left in the display's settings.
enum ColorProfiles {
    struct Info: Equatable {
        var factory: URL?
        var current: URL?
        /// Overrides stored for the display, by profile id. Entries under ids the display
        /// doesn't have (left behind by other apps) are listed here but ColorSync ignores
        /// them and refuses to change them, so Open Display leaves them alone.
        var custom: [String: URL]

        /// True when the display uses its own profile.
        var isPinned: Bool { factory != nil && current == factory }
    }

    private static var deviceClass: CFString { kColorSyncDisplayDeviceClass.takeUnretainedValue() }
    private static let srgb = URL(fileURLWithPath: "/System/Library/ColorSync/Profiles/sRGB Profile.icc")

    private static func deviceUUID(_ id: CGDirectDisplayID) -> CFUUID? {
        CGDisplayCreateUUIDFromDisplayID(id)?.takeRetainedValue()
    }

    private static func url(_ value: Any?) -> URL? {
        if let u = value as? URL { return u }
        if let s = value as? String { return URL(string: s) }
        return nil
    }

    static func info(_ id: CGDirectDisplayID) -> Info? {
        guard let uuid = deviceUUID(id),
              let device = ColorSyncDeviceCopyDeviceInfo(deviceClass, uuid)?.takeRetainedValue() as? [String: Any] else { return nil }
        let factories = device[kColorSyncFactoryProfiles.takeUnretainedValue() as String] as? [String: Any] ?? [:]
        let defaultID = factories[kColorSyncDeviceDefaultProfileID.takeUnretainedValue() as String] as? String ?? "1"
        let factoryEntry = factories[defaultID] as? [String: Any]
        let factory = url(factoryEntry?[kColorSyncDeviceProfileURL.takeUnretainedValue() as String])
        var custom: [String: URL] = [:]
        for (key, value) in device[kColorSyncCustomProfiles.takeUnretainedValue() as String] as? [String: Any] ?? [:] {
            if let u = url(value) { custom[key] = u }
        }
        return Info(factory: factory, current: custom[defaultID] ?? factory, custom: custom)
    }

    /// The profile's own name, for example "VG27AQE5A" or "Color LCD".
    static func name(_ url: URL?) -> String? {
        guard let url, let profile = ColorSyncProfileCreateWithURL(url as CFURL, nil)?.takeRetainedValue() else { return nil }
        return ColorSyncProfileCopyDescriptionString(profile)?.takeRetainedValue() as String?
    }

    private static func setCustom(_ id: CGDirectDisplayID, _ slots: [String: Any]) -> Bool {
        guard let uuid = deviceUUID(id) else { return false }
        var dict = slots
        dict[kColorSyncProfileUserScope.takeUnretainedValue() as String] = kCFPreferencesCurrentUser as String
        return ColorSyncDeviceSetCustomProfiles(deviceClass, uuid, dict as CFDictionary)
    }

    /// Uses the display's own profile.
    @discardableResult
    static func pin(_ id: CGDirectDisplayID) -> Bool {
        guard let factory = info(id)?.factory else { return false }
        return setCustom(id, [kColorSyncDeviceDefaultProfileID.takeUnretainedValue() as String: factory])
    }

    /// Shows colours without conversion (sRGB in, sent as-is) while Hold to Compare is down.
    @discardableResult
    static func showUncorrected(_ id: CGDirectDisplayID) -> Bool {
        setCustom(id, [kColorSyncDeviceDefaultProfileID.takeUnretainedValue() as String: srgb])
    }
}
