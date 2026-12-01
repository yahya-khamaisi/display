import Foundation

/// A mode the person chose, stored by what it looks like so it survives the system
/// renumbering its modes.
struct SavedMode: Codable, Equatable {
    var width: Int
    var height: Int
    var hiDPI: Bool
    var refresh: Double
    var outputWidth: Int
    var outputHeight: Int
}

/// What Open Display remembers for one display, keyed by the display's stable id.
struct DisplayPrefs: Codable, Equatable {
    var mode: SavedMode?
    var accurateColor = true
    /// Brightness (0...1) for a monitor Open Display dims in software, because it doesn't
    /// take brightness over DDC. Monitors that do keep their own setting.
    var brightness: Double?

    init(mode: SavedMode? = nil, accurateColor: Bool = true, brightness: Double? = nil) {
        self.mode = mode
        self.accurateColor = accurateColor
        self.brightness = brightness
    }

    init(from decoder: Decoder) throws {
        let c = try decoder.container(keyedBy: CodingKeys.self)
        mode = try c.decodeIfPresent(SavedMode.self, forKey: .mode)
        accurateColor = try c.decodeIfPresent(Bool.self, forKey: .accurateColor) ?? true
        brightness = try c.decodeIfPresent(Double.self, forKey: .brightness)
    }
}

struct AppSettings: Codable, Equatable {
    var displays: [String: DisplayPrefs] = [:]
    /// Turn the built-in display off while a monitor is connected, and back on without one.
    var autoOffBuiltIn = true
    /// Put back the chosen mode and color when a display reconnects.
    var restoreOnReconnect = true
    /// The built-in display's id, so it can be turned back on while it's off and unlisted.
    var builtInID: UInt32?

    init() {}

    init(from decoder: Decoder) throws {
        let c = try decoder.container(keyedBy: CodingKeys.self)
        displays = try c.decodeIfPresent([String: DisplayPrefs].self, forKey: .displays) ?? [:]
        autoOffBuiltIn = try c.decodeIfPresent(Bool.self, forKey: .autoOffBuiltIn) ?? true
        restoreOnReconnect = try c.decodeIfPresent(Bool.self, forKey: .restoreOnReconnect) ?? true
        builtInID = try c.decodeIfPresent(UInt32.self, forKey: .builtInID)
    }

    func prefs(_ id: String) -> DisplayPrefs { displays[id] ?? DisplayPrefs() }

    static func load(from url: URL) -> AppSettings {
        guard let data = try? Data(contentsOf: url),
              let settings = try? JSONDecoder().decode(AppSettings.self, from: data) else { return AppSettings() }
        return settings
    }

    func save(to url: URL) throws {
        try FileManager.default.createDirectory(at: url.deletingLastPathComponent(), withIntermediateDirectories: true)
        let encoder = JSONEncoder()
        encoder.outputFormatting = [.prettyPrinted, .sortedKeys]
        try encoder.encode(self).write(to: url, options: .atomic)
    }
}

/// What the built-in display should do after displays change.
enum BuiltInAction: Equatable { case none, turnOff, turnOn }

/// The rule behind "Turn Off When a Monitor Connects". `overridden` is true when the
/// person switched the built-in back on by hand while a monitor was connected; that
/// holds until the set of monitors changes.
func builtInAction(autoOff: Bool, overridden: Bool, hasMonitor: Bool, builtInOn: Bool,
                   turnedOffByUs: Bool, lidClosed: Bool) -> BuiltInAction {
    if !hasMonitor {
        // Never leave the Mac without a screen: bring back what we switched off.
        return !builtInOn && turnedOffByUs && !lidClosed ? .turnOn : .none
    }
    guard autoOff, !overridden else { return .none }
    return builtInOn ? .turnOff : .none
}
