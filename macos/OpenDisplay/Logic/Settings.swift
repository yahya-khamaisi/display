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
    /// True for a variable rate (ProMotion, Adaptive-Sync, Dynamic): `refresh` is its top.
    /// Missing in choices saved by earlier versions, which matched either kind.
    var variable: Bool? = nil
}

/// What the app remembers for one display, keyed by the display's stable id.
struct DisplayPrefs: Codable, Equatable {
    var mode: SavedMode?
    var accurateColor = true
    /// Brightness (0...1) for a monitor the app dims in software, because it doesn't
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
    /// Move every display (built-in and monitors) to the suggested brightness when a new period
    /// (day, evening, night) starts. Off unless turned on: the mark under the slider still shows it.
    var autoBrightness = false
    /// The built-in display's id, so it can be turned back on while it's off and unlisted.
    var builtInID: UInt32?
    /// The period whose suggested brightness was last applied ("2026-12-04 evening") and the
    /// displays that got it, so each display gets it once per period, across restarts too.
    var suggestedPeriod: String?
    var suggestedDisplays: [String] = []

    init() {}

    init(from decoder: Decoder) throws {
        let c = try decoder.container(keyedBy: CodingKeys.self)
        displays = try c.decodeIfPresent([String: DisplayPrefs].self, forKey: .displays) ?? [:]
        autoOffBuiltIn = try c.decodeIfPresent(Bool.self, forKey: .autoOffBuiltIn) ?? true
        restoreOnReconnect = try c.decodeIfPresent(Bool.self, forKey: .restoreOnReconnect) ?? true
        autoBrightness = try c.decodeIfPresent(Bool.self, forKey: .autoBrightness) ?? false
        builtInID = try c.decodeIfPresent(UInt32.self, forKey: .builtInID)
        suggestedPeriod = try c.decodeIfPresent(String.self, forKey: .suggestedPeriod)
        suggestedDisplays = try c.decodeIfPresent([String].self, forKey: .suggestedDisplays) ?? []
    }

    /// Records that `display` gets the suggested brightness for `period`. False when it already
    /// had it: then the person's own level stands until the next period.
    mutating func takeSuggestion(_ period: String, for display: String) -> Bool {
        if suggestedPeriod != period {
            suggestedPeriod = period
            suggestedDisplays = []
        }
        guard !suggestedDisplays.contains(display) else { return false }
        suggestedDisplays.append(display)
        return true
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

/// The rule behind the one built-in switch, "Turn Off With a Monitor": with it on, the
/// built-in is off while a monitor is connected. Once the last monitor is unplugged, the
/// built-in comes back on, whoever turned it off, so the Mac is never left without a screen.
/// When the switch goes off with a monitor still connected, it comes back only if the app
/// turned it off. Never into a closed lid.
func builtInAction(autoOff: Bool, hasMonitor: Bool, builtInOn: Bool,
                   turnedOffByUs: Bool, lidClosed: Bool) -> BuiltInAction {
    if autoOff && hasMonitor { return builtInOn ? .turnOff : .none }
    if builtInOn || lidClosed { return .none }
    return !hasMonitor || turnedOffByUs ? .turnOn : .none
}
