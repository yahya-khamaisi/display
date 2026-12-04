import Foundation
import ObjectiveC

/// The mode list System Settings uses (MonitorPanel, private).
///
/// CoreGraphics only lists some scaled HiDPI sizes while they're active: on a 1440p
/// monitor, leave 2048 × 1152 HiDPI and it vanishes from `CGDisplayCopyAllDisplayModes`.
/// MonitorPanel lists every mode System Settings can show ("Show all resolutions"), so
/// Open Display reads and sets modes through it. It's loaded at run time; without it the
/// app falls back to CoreGraphics.
enum MonitorPanel {
    private static let loaded: Bool = {
        dlopen("/System/Library/PrivateFrameworks/MonitorPanel.framework/MonitorPanel", RTLD_LAZY) != nil
            && NSClassFromString("MPDisplayMgr") != nil
    }()

    static var isAvailable: Bool { loaded }

    private static func display(_ id: UInt32) -> NSObject? {
        guard loaded, let cls = NSClassFromString("MPDisplayMgr") as? NSObject.Type else { return nil }
        let manager = cls.init()
        guard manager.responds(to: NSSelectorFromString("displays")),
              let displays = manager.value(forKey: "displays") as? [NSObject] else { return nil }
        return displays.first { ($0.value(forKey: "displayID") as? NSNumber)?.uint32Value == id }
    }

    private static func int(_ o: NSObject, _ key: String) -> Int? {
        guard o.responds(to: NSSelectorFromString(key)) else { return nil }
        return (o.value(forKey: key) as? NSNumber)?.intValue
    }

    private static func double(_ o: NSObject, _ key: String) -> Double? {
        guard o.responds(to: NSSelectorFromString(key)) else { return nil }
        return (o.value(forKey: key) as? NSNumber)?.doubleValue
    }

    private static func bool(_ o: NSObject, _ key: String) -> Bool {
        guard o.responds(to: NSSelectorFromString(key)) else { return false }
        return (o.value(forKey: key) as? NSNumber)?.boolValue ?? false
    }

    private static func raw(_ m: NSObject) -> RawMode? {
        guard let w = int(m, "width"), let h = int(m, "height"), let number = int(m, "modeNumber") else { return nil }
        let hiDPI = bool(m, "isHiDPI")
        let pw = int(m, "pixelsWide") ?? (hiDPI ? w * 2 : w)
        let ph = int(m, "pixelsHigh") ?? (hiDPI ? h * 2 : h)
        // A variable mode (ProMotion, or "Variable (48–144 Hertz)" on an Adaptive-Sync monitor)
        // reports its range. A fixed mode reports its rate rounded down (59 for 59.94 Hz) and
        // the exact rate as its low end.
        let variable = bool(m, "isVRR")
        let top = double(m, "refreshRate") ?? 0
        let low = double(m, "minRefreshRate") ?? 0
        let refresh = !variable && low > 0 && abs(low - top) < 1 ? low : top
        return RawMode(width: w, height: h, pixelWidth: max(pw, hiDPI ? w * 2 : w), pixelHeight: max(ph, hiDPI ? h * 2 : h),
                       refresh: refresh, isNative: bool(m, "isNativeMode"), id: Int32(number),
                       isVariable: variable, minRefresh: variable ? low : 0, isProMotion: variable && bool(m, "isProMotion"))
    }

    /// Every desktop mode and the current one, or nil if MonitorPanel isn't available.
    static func modes(_ id: UInt32) -> (all: [RawMode], current: RawMode?)? {
        guard let d = display(id), d.responds(to: NSSelectorFromString("allModes")),
              let list = d.value(forKey: "allModes") as? [NSObject], !list.isEmpty else { return nil }
        // "Safe" modes are the ones the display says it supports.
        let checksSafe = list.first?.responds(to: NSSelectorFromString("isSafeMode")) ?? false
        let all = list.filter { !bool($0, "isInterlaced") && (!checksSafe || bool($0, "isSafeMode")) }
            .compactMap(raw)
            // Desktop sizes only, and no film/TV rates (24, 25, 30 Hz) next to real refresh rates.
            // 47.95 Hz stays: System Settings offers it on a MacBook Pro.
            .filter { $0.width >= 800 && $0.height >= 500 && ($0.refresh == 0 || $0.refresh >= 47) }
        let current = (d.value(forKey: "currentMode") as? NSObject).flatMap(raw)
        return (all, current)
    }

    /// Switches to a mode by its MonitorPanel number. Returns false if that's not possible.
    @discardableResult
    static func setMode(_ id: UInt32, number: Int32) -> Bool {
        guard let d = display(id) else { return false }
        let sel = NSSelectorFromString("setModeNumber:")
        guard d.responds(to: sel), let imp = d.method(for: sel) else { return false }
        typealias Fn = @convention(c) (AnyObject, Selector, Int32) -> Void
        unsafeBitCast(imp, to: Fn.self)(d, sel, number)
        return true
    }
}
