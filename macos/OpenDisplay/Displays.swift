import AppKit
import CoreGraphics

/// One active display and the modes it offers.
struct Display: Identifiable, Equatable {
    let id: CGDirectDisplayID
    var uuid: String
    var name: String
    var isBuiltin: Bool
    var isMain: Bool
    var current: RawMode?
    var model: ModeModel
    /// False while macOS lists the display without a name: a monitor still waking up, for a
    /// few seconds under a temporary id.
    var hasName = true

    /// Listed with its stable id and its name: the display itself, not a moment of a change.
    var isSettled: Bool { hasName && !uuid.hasPrefix("display-") }

    static func == (a: Display, b: Display) -> Bool {
        a.id == b.id && a.uuid == b.uuid && a.name == b.name && a.hasName == b.hasName && a.isMain == b.isMain
            && a.current == b.current && a.model.modes == b.model.modes
    }

    var position: ModePosition? { current.flatMap { model.position(of: $0) } }
}

enum Displays {
    /// Active displays, skipping any that only mirror another.
    static func activeIDs() -> [CGDirectDisplayID] {
        var count: UInt32 = 0
        CGGetActiveDisplayList(0, nil, &count)
        var ids = [CGDirectDisplayID](repeating: 0, count: Int(count))
        CGGetActiveDisplayList(count, &ids, &count)
        return ids.prefix(Int(count)).filter { CGDisplayMirrorsDisplay($0) == kCGNullDirectDisplay }
    }

    static func uuid(_ id: CGDirectDisplayID) -> String {
        guard let ref = CGDisplayCreateUUIDFromDisplayID(id)?.takeRetainedValue(),
              let str = CFUUIDCreateString(nil, ref) as String? else { return "display-\(id)" }
        return str
    }

    static func cgModes(_ id: CGDirectDisplayID) -> [CGDisplayMode] {
        let options = [kCGDisplayShowDuplicateLowResolutionModes: kCFBooleanTrue] as CFDictionary
        return ((CGDisplayCopyAllDisplayModes(id, options) as? [CGDisplayMode]) ?? []).filter { $0.isUsableForDesktopGUI() }
    }

    static func raw(_ m: CGDisplayMode) -> RawMode {
        RawMode(width: m.width, height: m.height, pixelWidth: m.pixelWidth, pixelHeight: m.pixelHeight,
                refresh: m.refreshRate, isNative: m.ioFlags & 0x0200_0000 != 0, id: m.ioDisplayModeID)
    }

    static func screen(_ id: CGDirectDisplayID) -> NSScreen? {
        NSScreen.screens.first { ($0.deviceDescription[NSDeviceDescriptionKey("NSScreenNumber")] as? NSNumber)?.uint32Value == id }
    }

    static func display(_ id: CGDirectDisplayID) -> Display {
        let builtin = CGDisplayIsBuiltin(id) != 0
        let screenName = screen(id)?.localizedName.trimmingCharacters(in: .whitespaces) ?? ""
        let name = screenName.isEmpty ? (builtin ? "Built-in Display" : "Display \(id)") : screenName
        let modes: [RawMode]
        let current: RawMode?
        if let mp = MonitorPanel.modes(id) {
            modes = mp.all
            current = mp.current
        } else {
            modes = cgModes(id).map(raw)
            current = CGDisplayCopyDisplayMode(id).map(raw)
        }
        return Display(id: id, uuid: uuid(id), name: name, isBuiltin: builtin, isMain: CGDisplayIsMain(id) != 0,
                       current: current, model: ModeModel(modes: modes), hasName: builtin || !screenName.isEmpty)
    }

    static func all() -> [Display] {
        activeIDs().map(display).sorted { ($0.isBuiltin ? 0 : 1, CGDisplayBounds($0.id).minX) < ($1.isBuiltin ? 0 : 1, CGDisplayBounds($1.id).minX) }
    }

    /// Switches a display to a mode. Returns false if the system refused.
    @discardableResult
    static func apply(_ mode: RawMode, to id: CGDirectDisplayID) -> Bool {
        // Modes came from MonitorPanel when it's available, so their ids are its mode numbers.
        if MonitorPanel.isAvailable { return MonitorPanel.setMode(id, number: mode.id) }
        guard let cg = cgModes(id).first(where: { raw($0) == mode })
                ?? cgModes(id).first(where: { $0.ioDisplayModeID == mode.id }) else { return false }
        var config: CGDisplayConfigRef?
        guard CGBeginDisplayConfiguration(&config) == .success else { return false }
        guard CGConfigureDisplayWithDisplayMode(config, id, cg, nil) == .success else {
            CGCancelDisplayConfiguration(config)
            return false
        }
        return CGCompleteDisplayConfiguration(config, .permanently) == .success
    }
}
