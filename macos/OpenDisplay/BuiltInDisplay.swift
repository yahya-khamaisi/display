import CoreGraphics
import Foundation
import IOKit
import IOKit.ps

/// Turning the built-in display off and on without closing the lid.
///
/// macOS has no public call for this. `CGSConfigureDisplayEnabled` (SkyLight) is what
/// every display utility uses; it's looked up at run time, so if a future macOS drops it
/// the switch is hidden and the app still launches.
enum BuiltInDisplay {
    private typealias ConfigureEnabled = @convention(c) (CGDisplayConfigRef?, CGDirectDisplayID, Bool) -> CGError
    private static let configureEnabled: ConfigureEnabled? = {
        guard let sym = dlsym(UnsafeMutableRawPointer(bitPattern: -2), "CGSConfigureDisplayEnabled") else { return nil }
        return unsafeBitCast(sym, to: ConfigureEnabled.self)
    }()

    static var canSwitch: Bool { configureEnabled != nil }

    @discardableResult
    static func setEnabled(_ id: CGDirectDisplayID, _ enabled: Bool) -> Bool {
        guard let configureEnabled else { return false }
        var config: CGDisplayConfigRef?
        guard CGBeginDisplayConfiguration(&config) == .success else { return false }
        guard configureEnabled(config, id, enabled) == .success else {
            CGCancelDisplayConfiguration(config)
            return false
        }
        return CGCompleteDisplayConfiguration(config, .permanently) == .success
    }

    static func isActive(_ id: CGDirectDisplayID) -> Bool {
        Displays.activeIDs().contains(id)
    }

    /// The built-in display's id: the active one if it's on, otherwise the one we remembered.
    static func findID(remembered: UInt32?) -> CGDirectDisplayID? {
        if let on = Displays.activeIDs().first(where: { CGDisplayIsBuiltin($0) != 0 }) { return on }
        var count: UInt32 = 0
        CGGetOnlineDisplayList(0, nil, &count)
        var ids = [CGDirectDisplayID](repeating: 0, count: Int(count))
        CGGetOnlineDisplayList(count, &ids, &count)
        if let online = ids.prefix(Int(count)).first(where: { CGDisplayIsBuiltin($0) != 0 }) { return online }
        if let remembered { return remembered }
        // A switched-off built-in isn't listed, but its id still answers. Unknown ids
        // answer -1, so only an exact 1 counts.
        return (1...16).map(CGDirectDisplayID.init).first { CGDisplayIsBuiltin($0) == 1 }
    }

    /// True on a laptop. A Mac without an internal battery has no built-in display to manage.
    static var isLaptop: Bool {
        guard let info = IOPSCopyPowerSourcesInfo()?.takeRetainedValue(),
              let list = IOPSCopyPowerSourcesList(info)?.takeRetainedValue() as? [CFTypeRef] else { return false }
        return list.contains { source in
            let desc = IOPSGetPowerSourceDescription(info, source)?.takeUnretainedValue() as? [String: Any]
            return desc?[kIOPSTypeKey] as? String == kIOPSInternalBatteryType
        }
    }

    /// The lid is closed: the built-in display can't be turned on.
    static var lidClosed: Bool {
        let root = IOServiceGetMatchingService(kIOMainPortDefault, IOServiceMatching("IOPMrootDomain"))
        guard root != 0 else { return false }
        defer { IOObjectRelease(root) }
        let value = IORegistryEntryCreateCFProperty(root, "AppleClamshellState" as CFString, kCFAllocatorDefault, 0)?.takeRetainedValue()
        return (value as? Bool) ?? false
    }
}
