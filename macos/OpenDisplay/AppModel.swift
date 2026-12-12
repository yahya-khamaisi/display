import AppKit
import Combine
import CoreGraphics
import ServiceManagement
import os

let log = Logger(subsystem: "com.yahyakhamaisi.opendisplay", category: "model")

/// A tab in the display picker. The built-in display keeps its tab while it's off.
struct DisplayTab: Identifiable, Equatable {
    static let builtInID = "builtin"
    let id: String
    let label: String
    var isBuiltin: Bool { id == Self.builtInID }
}

/// A resolution or refresh change waiting for Keep or Revert.
struct PendingChange: Equatable {
    var tab: String
    var displayID: CGDirectDisplayID
    var previous: RawMode
    var secondsLeft: Int
}

enum Page { case main, settings }

/// Everything the panel shows and does. One per app.
@MainActor
final class AppModel: ObservableObject {
    static let shared = AppModel()
    static let revertSeconds = 15

    @Published var settings: AppSettings { didSet { if settings != oldValue { scheduleSave() } } }
    @Published private(set) var displays: [Display] = []
    @Published var selectedTab: String = ""
    @Published var page: Page = .main
    @Published private(set) var pending: PendingChange?
    @Published private(set) var builtInOn = false
    @Published private(set) var lidClosed = false
    @Published private(set) var profiles: [CGDirectDisplayID: ColorProfiles.Info] = [:]
    /// Brightness (0...1) of each display that can change it. No entry: no slider.
    @Published private(set) var brightness: [CGDirectDisplayID: Double] = [:]
    @Published var openAtLogin = SMAppService.mainApp.status == .enabled

    let isLaptop = BuiltInDisplay.isLaptop
    private(set) var builtInID: CGDirectDisplayID?
    /// True when the app switched the built-in off, so it can switch it back on.
    private(set) var turnedOffByUs = false
    private var knownDisplays = Set<CGDirectDisplayID>()
    /// When the app last changed a display itself, so its own changes aren't taken for reconnects.
    private var lastOwnChange = Date.distantPast
    /// Until then, every settled display change puts back every display's saved mode, not only a
    /// reconnected one's. Set at launch and when the app switches the built-in display: at login
    /// macOS (and the switch itself) can bring a monitor back at another size, and those changes
    /// look like the app's own, so the reconnect rule alone skips them.
    private var restoreAllUntil = Date.distantPast
    private static let restoreAllWindow: TimeInterval = 10
    private var settleRetries = 0
    /// While the screens sleep, macOS swaps each monitor for a stand-in (" (AirPlay)", with the
    /// monitor's id and no modes). Display changes then wait until the screens wake.
    private var screensAsleep = false
    private var started = false
    private var saveWork: DispatchWorkItem?
    private var changeWork: DispatchWorkItem?
    private var timer: Timer?
    private var suggestionTimer: Timer?
    private var ddc: [CGDirectDisplayID: DDCChannel] = [:]
    /// Monitors that don't take brightness over DDC, so the app dims them in software.
    private var softwareDimmed = Set<CGDirectDisplayID>()
    /// When the person last moved a Brightness slider, so a slow read doesn't jump it back.
    private var lastBrightnessChange = Date.distantPast
    private var place: (zone: String, coordinates: Coordinates?)?

    /// ~/Library/Application Support/Display/config.json. Settings were in "Open Display"
    /// before the app was renamed; the first start moves them.
    nonisolated static let settingsURL: URL = {
        let support = FileManager.default.urls(for: .applicationSupportDirectory, in: .userDomainMask)[0]
        return Folders.use(support.appendingPathComponent("Display", isDirectory: true),
                           movingFrom: support.appendingPathComponent("Open Display", isDirectory: true))
            .appendingPathComponent("config.json")
    }()

    private init() {
        settings = AppSettings.load(from: Self.settingsURL)
    }

    // MARK: Lifecycle

    func start() {
        guard !started else { return }
        started = true
        CGDisplayRegisterReconfigurationCallback({ _, flags, _ in
            guard !flags.contains(.beginConfigurationFlag) else { return }
            DispatchQueue.main.async { MainActor.assumeIsolated { AppModel.shared.displaysChanged() } }
        }, nil)
        let workspace = NSWorkspace.shared.notificationCenter
        workspace.addObserver(forName: NSWorkspace.didWakeNotification, object: nil, queue: .main) { _ in
            MainActor.assumeIsolated { AppModel.shared.displaysChanged() }
        }
        workspace.addObserver(forName: NSWorkspace.screensDidSleepNotification, object: nil, queue: .main) { _ in
            MainActor.assumeIsolated { AppModel.shared.screensAsleep = true }
        }
        workspace.addObserver(forName: NSWorkspace.screensDidWakeNotification, object: nil, queue: .main) { _ in
            MainActor.assumeIsolated {
                AppModel.shared.screensAsleep = false
                AppModel.shared.displaysChanged()
            }
        }
        // Posted once macOS has applied a profile change (Accurate Color).
        NotificationCenter.default.addObserver(forName: NSApplication.didChangeScreenParametersNotification, object: nil, queue: .main) { _ in
            MainActor.assumeIsolated { AppModel.shared.reapplySoftwareBrightness() }
        }
        refresh()
        knownDisplays = Set(displays.map(\.id))
        // Off at launch with a monitor connected and the rule on: the rule is why, so it
        // also brings the built-in back when the monitor goes.
        if isLaptop, builtInID != nil, !builtInOn, hasMonitor, settings.autoOffBuiltIn { turnedOffByUs = true }
        for d in displays {
            let mode = d.current.map { m in "\(m.width)x\(m.height)" + (m.isHiDPI ? "@2x" : "") + "@\(m.refresh)" } ?? "none"
            log.notice("\(d.name, privacy: .public): at launch \(mode, privacy: .public)")
        }
        applyBuiltInRule()
        // The app opens at login, where nothing "reconnects": put saved sizes back now, and
        // again after the changes that follow (the built-in switch above, macOS settling).
        restoreAll("launch")
        applyColorAll()
        readBrightness(rescan: true)
        // A new period (sunrise, sunset, night) is noticed within a minute.
        suggestionTimer = Timer.scheduledTimer(withTimeInterval: 60, repeats: true) { _ in
            MainActor.assumeIsolated { AppModel.shared.applySuggestion() }
        }
    }

    func stop() {
        if !softwareDimmed.isEmpty { Brightness.restoreSoftware() }
        // Never leave the Mac with a dark built-in screen after quitting.
        if turnedOffByUs, let id = builtInID, !BuiltInDisplay.isActive(id) { BuiltInDisplay.setEnabled(id, true) }
        try? settings.save(to: Self.settingsURL)
    }

    private func scheduleSave() {
        saveWork?.cancel()
        let work = DispatchWorkItem { [weak self] in try? self?.settings.save(to: Self.settingsURL) }
        saveWork = work
        DispatchQueue.main.asyncAfter(deadline: .now() + 0.5, execute: work)
    }

    // MARK: Displays

    func refresh() {
        let list = Displays.all()
        if list != displays { displays = list }
        lidClosed = BuiltInDisplay.lidClosed
        if let on = list.first(where: \.isBuiltin) {
            builtInID = on.id
            if settings.builtInID != on.id { settings.builtInID = on.id }
        } else if builtInID == nil {
            builtInID = BuiltInDisplay.findID(remembered: settings.builtInID)
        }
        builtInOn = list.contains(where: \.isBuiltin)
        if !hasUnsettledDisplay, !tabs.contains(where: { $0.id == selectedTab }) {
            selectedTab = tabs.first(where: { !$0.isBuiltin && displays.first(where: \.isMain)?.uuid == $0.id })?.id
                ?? tabs.last?.id ?? ""
        }
        for d in list { profiles[d.id] = ColorProfiles.info(d.id) }
    }

    /// Display changes arrive in bursts; act once they settle.
    func displaysChanged() {
        changeWork?.cancel()
        let work = DispatchWorkItem { [weak self] in
            MainActor.assumeIsolated { self?.handleChange() }
        }
        changeWork = work
        DispatchQueue.main.asyncAfter(deadline: .now() + 0.5, execute: work)
    }

    /// Mid-change, macOS can briefly list a display without its stable id or its name.
    private var hasUnsettledDisplay: Bool { displays.contains { !$0.isSettled } }

    private func handleChange() {
        guard !screensAsleep else { return }
        refresh()
        // A waking monitor can take about three seconds to get its name back.
        if hasUnsettledDisplay && settleRetries < 10 {
            settleRetries += 1
            displaysChanged()
            return
        }
        settleRetries = 0
        // Displays are tracked by their system number, which a mode change doesn't touch;
        // one that went away and came back is a reconnect.
        let now = Set(displays.map(\.id))
        let arrived = now.subtracting(knownDisplays)
        let ownChange = Date().timeIntervalSince(lastOwnChange) < 4
        let restoreAllNow = Date() < restoreAllUntil
        log.notice("displays changed: \(now.count) now, \(arrived.count) arrived, own change: \(ownChange), restore all: \(restoreAllNow)")
        knownDisplays = now
        if restoreAllNow {
            restoreAll("settled")
        } else if settings.restoreOnReconnect && !ownChange && pending == nil {
            for d in displays where arrived.contains(d.id) { restoreMode(d) }
        }
        applyBuiltInRule()
        applyColorAll()
        readBrightness(rescan: true)
    }

    var tabs: [DisplayTab] {
        var list: [DisplayTab] = []
        if isLaptop && BuiltInDisplay.canSwitch && (builtInOn || builtInID != nil) {
            list.append(DisplayTab(id: DisplayTab.builtInID, label: builtInOn ? "Built-in" : "Built-in · Off"))
        }
        for d in displays where !d.isBuiltin { list.append(DisplayTab(id: d.uuid, label: d.name)) }
        if list.isEmpty, let d = displays.first { list.append(DisplayTab(id: d.uuid, label: d.name)) }
        return list
    }

    func display(for tab: String) -> Display? {
        tab == DisplayTab.builtInID ? displays.first(where: \.isBuiltin) : displays.first { $0.uuid == tab }
    }

    // MARK: Modes

    private func tabID(_ d: Display) -> String { d.isBuiltin ? DisplayTab.builtInID : d.uuid }

    /// Applies a mode. Resolution and refresh changes wait for Keep; size changes don't.
    private func apply(_ mode: RawMode, to d: Display, confirm: Bool) {
        guard let previous = d.current, previous != mode else { return }
        log.notice("apply \(d.name, privacy: .public): \(previous.width)x\(previous.height)@\(previous.refresh) -> \(mode.width)x\(mode.height)\(mode.isHiDPI ? "@2x" : "")@\(mode.refresh) confirm=\(confirm)")
        lastOwnChange = Date()
        guard Displays.apply(mode, to: d.id) else { log.error("apply refused"); return }
        if confirm {
            let original = pending?.displayID == d.id ? pending!.previous : previous
            pending = PendingChange(tab: tabID(d), displayID: d.id, previous: original, secondsLeft: Self.revertSeconds)
            startCountdown()
        } else {
            remember(mode, for: d)
        }
        refresh()
    }

    func setStop(_ d: Display, _ stop: SizeStop) {
        log.notice("setStop \(stop.key, privacy: .public)")
        guard let pos = d.position else { return }
        let hz = ModeModel.keepRate(d.model.rates(at: pos.output, stop: stop), preferring: pos.refresh)
        if let mode = d.model.mode(output: pos.output, stop: stop, refresh: hz) { apply(mode, to: d, confirm: false) }
    }

    func setOutput(_ d: Display, _ output: PixelSize) {
        log.notice("setOutput \(output.description, privacy: .public)")
        guard let pos = d.position, output != pos.output,
              let stop = d.model.closestStop(at: output, scale: ModeModel.scale(of: pos.stop, at: pos.output)) else { return }
        let hz = ModeModel.keepRate(d.model.rates(at: output, stop: stop), preferring: pos.refresh)
        if let mode = d.model.mode(output: output, stop: stop, refresh: hz) { apply(mode, to: d, confirm: true) }
    }

    func setRefresh(_ d: Display, _ rate: RefreshRate) {
        log.notice("setRefresh \(rate.description, privacy: .public)")
        guard let pos = d.position, !rate.matches(pos.refresh),
              let mode = d.model.mode(output: pos.output, stop: pos.stop, refresh: rate) else { return }
        apply(mode, to: d, confirm: true)
    }

    func keep() {
        timer?.invalidate()
        if let p = pending, let d = displays.first(where: { $0.id == p.displayID }), let current = d.current { remember(current, for: d) }
        pending = nil
    }

    func revert() {
        timer?.invalidate()
        guard let p = pending else { return }
        pending = nil
        log.notice("revert -> \(p.previous.width)x\(p.previous.height)@\(p.previous.refresh)")
        lastOwnChange = Date()
        Displays.apply(p.previous, to: p.displayID)
        refresh()
    }

    private func startCountdown() {
        timer?.invalidate()
        timer = Timer.scheduledTimer(withTimeInterval: 1, repeats: true) { _ in
            MainActor.assumeIsolated {
                let model = AppModel.shared
                guard var p = model.pending else { model.timer?.invalidate(); return }
                p.secondsLeft -= 1
                if p.secondsLeft <= 0 { model.revert() } else { model.pending = p }
            }
        }
    }

    private func remember(_ mode: RawMode, for d: Display) {
        settings.displays[d.uuid, default: DisplayPrefs()].mode = d.model.saved(mode)
    }

    /// Puts back every display's saved mode, and keeps doing so for each display change in the
    /// next few seconds.
    private func restoreAll(_ why: String) {
        guard settings.restoreOnReconnect, pending == nil else { return }
        restoreAllUntil = Date().addingTimeInterval(Self.restoreAllWindow)
        var changed = false
        for d in displays where restoreMode(d, why: why) { changed = true }
        if changed { refresh() }
    }

    /// Puts back a display's saved mode (resolution, HiDPI size and refresh rate). True when it changed it.
    @discardableResult
    private func restoreMode(_ d: Display, why: String = "reconnect") -> Bool {
        guard let saved = settings.prefs(d.uuid).mode, let mode = d.model.mode(for: saved, current: d.current), mode != d.current else { return false }
        log.notice("restore (\(why, privacy: .public)) \(d.name, privacy: .public) -> \(mode.width)x\(mode.height)\(mode.isHiDPI ? "@2x" : "")@\(mode.refresh)")
        lastOwnChange = Date()
        return Displays.apply(mode, to: d.id)
    }

    // MARK: Accurate Color

    func accurate(_ d: Display) -> Bool { settings.prefs(d.uuid).accurateColor }

    func setAccurate(_ d: Display, _ on: Bool) {
        settings.displays[d.uuid, default: DisplayPrefs()].accurateColor = on
        if on { ColorProfiles.pin(d.id) }
        profiles[d.id] = ColorProfiles.info(d.id)
        reapplySoftwareBrightness()
    }

    func applyColorAll() {
        for d in displays where accurate(d) {
            if profiles[d.id]?.isPinned != true { ColorProfiles.pin(d.id) }
            profiles[d.id] = ColorProfiles.info(d.id)
        }
        reapplySoftwareBrightness()
    }

    func profileName(_ d: Display) -> String {
        ColorProfiles.name(profiles[d.id]?.factory) ?? d.name
    }

    // MARK: Brightness

    /// Reads each display's brightness. `rescan` looks for monitors' DDC channels again,
    /// which is needed after displays change.
    func readBrightness(rescan: Bool) {
        if rescan {
            ddc = Brightness.channels(for: displays)
            softwareDimmed.removeAll()
        }
        let ids = Set(displays.map(\.id))
        for id in brightness.keys where !ids.contains(id) { brightness[id] = nil }
        for d in displays {
            if d.isBuiltin {
                brightness[d.id] = Brightness.builtInSupported(d.id) ? Brightness.builtIn(d.id) : nil
                applySuggestion(to: [d])
            } else if softwareDimmed.contains(d.id) {
                continue
            } else if let channel = ddc[d.id] {
                channel.read { [weak self] value in
                    guard let self else { return }
                    guard let value else { return self.useSoftware(d) }
                    guard Date().timeIntervalSince(self.lastBrightnessChange) > 2 else { return }
                    if self.brightness[d.id] != value { self.brightness[d.id] = value }
                    self.applySuggestion(to: [d])
                }
            } else {
                useSoftware(d)
            }
        }
    }

    /// A monitor that doesn't answer over DDC (common over HDMI) gets software dimming,
    /// at the level the person last chose for it.
    private func useSoftware(_ d: Display) {
        guard displays.contains(where: { $0.id == d.id }) else { return }
        let level = settings.prefs(d.uuid).brightness ?? 1
        if softwareDimmed.insert(d.id).inserted || brightness[d.id] == nil { brightness[d.id] = level }
        log.notice("\(d.name, privacy: .public): no DDC, software brightness \(level)")
        if level < 1 { Brightness.dim(d.id, level) }
        applySuggestion(to: [d])
    }

    /// A profile change resets gamma when macOS applies it, a moment later, unless a table was
    /// set after the change. So dimming is set again straight after every profile change, and
    /// once more when macOS reports the change applied. Setting the table directly, without
    /// restoring ColorSync's first, keeps the screen from flashing to full brightness.
    func reapplySoftwareBrightness() {
        for id in softwareDimmed {
            if let level = brightness[id], level < 1 { Brightness.dim(id, level) }
        }
    }

    /// Called when the panel opens: the brightness keys or the monitor's own buttons may
    /// have changed it.
    func panelOpened() {
        readBrightness(rescan: hasMonitor && ddc.isEmpty)
    }

    func setBrightness(_ d: Display, _ value: Double) {
        let v = max(0, min(1, value))
        lastBrightnessChange = Date()
        brightness[d.id] = v
        if d.isBuiltin {
            Brightness.setBuiltIn(d.id, v)
        } else if softwareDimmed.contains(d.id) {
            Brightness.dim(d.id, v)
            settings.displays[d.uuid, default: DisplayPrefs()].brightness = v
        } else {
            ddc[d.id]?.write(v)
        }
    }

    /// Moves each display to the suggested brightness once per period (from sunrise, from
    /// sunset, and at night): the first time the app sees the display in that period.
    /// A slider moved after that keeps its level until the next period starts.
    func applySuggestion(to targets: [Display]? = nil, now: Date = .now) {
        #if DEBUG
        if CommandLine.arguments.contains("-preview") { return }   // design previews leave brightness alone
        #endif
        // Asleep, the screens can't show it; the screens waking brings the period's level.
        guard settings.autoBrightness, !screensAsleep else { return }
        let s = suggestion(at: now)
        let period = s.periodID(at: now, calendar: .current)
        for d in targets ?? displays where brightness[d.id] != nil && !d.uuid.isEmpty {
            guard settings.takeSuggestion(period, for: d.uuid) else { continue }
            log.notice("\(d.name, privacy: .public): suggested brightness \(s.level) for \(period, privacy: .public)")
            setBrightness(d, s.level)
        }
    }

    /// The level that suits the time of day, from sunrise and sunset where the Mac's time zone is.
    func suggestion(at date: Date = .now) -> BrightnessSuggestion {
        var date = date
        #if DEBUG
        // `-hour 20` previews the mark at another time of day.
        if UserDefaults.standard.object(forKey: "hour") != nil {
            date = Calendar.current.date(bySettingHour: UserDefaults.standard.integer(forKey: "hour"), minute: 0, second: 0, of: date) ?? date
        }
        #endif
        let calendar = Calendar.current
        let sun = coordinates().flatMap { Daylight.sunTimes(on: date, at: $0, calendar: calendar) }
        return BrightnessSuggestion.at(date, sun: sun, calendar: calendar)
    }

    /// Where the current time zone is, from the system's tz database. No location access.
    func coordinates() -> Coordinates? {
        let zone = TimeZone.current.identifier
        if let place, place.zone == zone { return place.coordinates }
        let table = (try? String(contentsOfFile: "/usr/share/zoneinfo/zone.tab", encoding: .utf8)) ?? ""
        let found = Daylight.coordinates(of: zone, zoneTab: table)
        place = (zone, found)
        return found
    }

    // MARK: Built-in display

    var hasMonitor: Bool { displays.contains { !$0.isBuiltin } }

    /// The one built-in switch. Off brings the built-in back on, whoever turned it off:
    /// there's no other switch for it in the panel.
    func setAutoOff(_ on: Bool) {
        settings.autoOffBuiltIn = on
        if !on, builtInID != nil, !builtInOn, !lidClosed { turnedOffByUs = true }
        applyBuiltInRule()
    }

    private func applyBuiltInRule() {
        guard isLaptop, let id = builtInID else { return }
        switch builtInAction(autoOff: settings.autoOffBuiltIn, hasMonitor: hasMonitor,
                             builtInOn: builtInOn, turnedOffByUs: turnedOffByUs, lidClosed: lidClosed) {
        case .turnOff:
            log.notice("built-in -> off (monitor connected)")
            lastOwnChange = Date()
            if BuiltInDisplay.setEnabled(id, false) { turnedOffByUs = true }
        case .turnOn:
            log.notice("built-in -> on (\(self.hasMonitor ? "switch off" : "no monitor", privacy: .public))")
            lastOwnChange = Date()
            if BuiltInDisplay.setEnabled(id, true) { turnedOffByUs = false }
        case .none:
            return
        }
        // Switching the built-in reshapes the desktop; macOS can bring the monitor back at another size.
        restoreAllUntil = Date().addingTimeInterval(Self.restoreAllWindow)
        refresh()
    }

    // MARK: Settings

    /// Turning it on starts with the current period: every display moves to its level now,
    /// as if the period had just started.
    func setAutoBrightness(_ on: Bool) {
        settings.autoBrightness = on
        if on { settings.suggestedPeriod = nil }
        applySuggestion()
    }

    func setOpenAtLogin(_ on: Bool) {
        try? on ? SMAppService.mainApp.register() : SMAppService.mainApp.unregister()
        openAtLogin = SMAppService.mainApp.status == .enabled
    }

    func openDisplaysSettings() {
        if let url = URL(string: "x-apple.systempreferences:com.apple.Displays-Settings.extension") { NSWorkspace.shared.open(url) }
    }
}
