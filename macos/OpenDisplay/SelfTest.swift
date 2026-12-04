import AppKit
import CoreGraphics
import ServiceManagement

/// `Display --selftest` prints what the app sees and checks it, without changing
/// anything, then exits. `--selftest --json` prints the same as JSON.
enum SelfTest {
    static func runIfRequested() {
        let args = CommandLine.arguments
        guard args.contains("--selftest") else { return }
        _ = NSApplication.shared
        let report = run()
        if args.contains("--json"),
           let data = try? JSONSerialization.data(withJSONObject: report.json, options: [.prettyPrinted, .sortedKeys]) {
            print(String(decoding: data, as: UTF8.self))
        } else {
            print(report.lines.joined(separator: "\n"))
        }
        exit(report.failures == 0 ? 0 : 1)
    }

    struct Report {
        var lines: [String] = []
        var json: [String: Any] = [:]
        var failures = 0

        mutating func check(_ ok: Bool, _ text: String) {
            lines.append((ok ? "PASS " : "FAIL ") + text)
            if !ok { failures += 1 }
        }
    }

    /// Open at Login as macOS has it for this copy of the app.
    private static var loginStatus: String {
        switch SMAppService.mainApp.status {
        case .enabled: "on"
        case .notRegistered: "off"
        case .requiresApproval: "waiting for approval in Login Items"
        case .notFound: "not found"
        @unknown default: "unknown"
        }
    }

    static func run() -> Report {
        var r = Report()
        let displays = Displays.all()
        let laptop = BuiltInDisplay.isLaptop
        let settings = AppSettings.load(from: AppModel.settingsURL)
        let builtIn = BuiltInDisplay.findID(remembered: settings.builtInID)
        r.lines.append("Display self-test")
        r.lines.append("open at login: \(loginStatus)")
        r.lines.append("laptop: \(laptop) · lid closed: \(BuiltInDisplay.lidClosed) · can switch built-in: \(BuiltInDisplay.canSwitch) · built-in id: \(builtIn.map(String.init) ?? "unknown")")
        r.check(!displays.isEmpty, "at least one active display")
        r.check(!laptop || BuiltInDisplay.canSwitch, "built-in on/off is available on this macOS")
        var list: [[String: Any]] = []
        let channels = Brightness.channels(for: displays)
        for d in displays {
            r.lines.append("")
            r.lines.append("\(d.name)\(d.isBuiltin ? " (built-in)" : "") · id \(d.id) · \(d.uuid)")
            var entry: [String: Any] = ["name": d.name, "id": d.id, "builtin": d.isBuiltin, "uuid": d.uuid]
            r.check(!d.model.modes.isEmpty, "\(d.name): modes listed (\(d.model.modes.count))")
            guard let current = d.current, let pos = d.position else {
                r.check(false, "\(d.name): current mode found in the controls")
                continue
            }
            let stops = d.model.stops(at: pos.output)
            let rates = d.model.rates(at: pos.output, stop: pos.stop)
            let outputs = d.model.outputs(including: pos.output)
            r.lines.append("  now: looks like \(current.size)\(current.isHiDPI ? " HiDPI" : "") · drawn \(current.backing) · \(current.rate)")
            r.lines.append("  native: \(d.model.native)")
            r.lines.append("  Resolution: \(outputs.map(\.description).joined(separator: ", ")) · current \(pos.output)")
            r.lines.append("  Size: \(stops.map { $0.size.description + ($0.isHiDPI ? " HiDPI" : "") }.joined(separator: ", "))")
            r.lines.append("  Refresh Rate: \(rates.map(\.description).joined(separator: ", "))")
            r.check(stops.contains(pos.stop), "\(d.name): current size is on the Size slider")
            r.check(rates.contains(pos.refresh), "\(d.name): current refresh rate is offered")
            r.check(outputs.first == d.model.native, "\(d.name): native resolution listed first")
            r.check(d.model.mode(output: pos.output, stop: pos.stop, refresh: pos.refresh) != nil, "\(d.name): controls lead back to a real mode")
            for out in outputs {
                for stop in d.model.stops(at: out) {
                    let ok = d.model.rates(at: out, stop: stop).allSatisfy { d.model.mode(output: out, stop: stop, refresh: $0) != nil }
                    if !ok { r.check(false, "\(d.name): \(out) / \(stop.size) has a rate with no mode") }
                }
            }
            if let info = ColorProfiles.info(d.id) {
                let name = ColorProfiles.name(info.factory) ?? "?"
                r.lines.append("  Profile: \(ColorProfiles.name(info.current) ?? "?") · own profile: \(name) · pinned: \(info.isPinned)")
                r.lines.append("  own profile file: \(info.factory?.path ?? "none")")
                if !info.custom.isEmpty {
                    r.lines.append("  custom slots: " + info.custom.map { "\($0.key) → \($0.value.lastPathComponent)" }.sorted().joined(separator: ", "))
                }
                r.check(info.factory != nil, "\(d.name): has its own profile from the display")
                if settings.prefs(d.uuid).accurateColor {
                    r.check(info.isPinned, "\(d.name): Accurate Color is on and the display uses its own profile")
                }
                entry["profile"] = ["current": info.current?.path ?? "", "factory": info.factory?.path ?? "", "pinned": info.isPinned]
            } else {
                r.check(false, "\(d.name): ColorSync knows this display")
            }
            // Information only: many monitors don't take brightness over DDC.
            let level: Double? = d.isBuiltin
                ? (Brightness.builtInSupported(d.id) ? Brightness.builtIn(d.id) : nil)
                : channels[d.id]?.readNow()
            let percent = level.map { "\(Int(($0 * 100).rounded()))%" }
            if d.isBuiltin {
                r.lines.append("  Brightness: \(percent ?? "not adjustable") · DisplayServices")
            } else if let percent {
                r.lines.append("  Brightness: \(percent) · DDC")
            } else {
                let saved = settings.prefs(d.uuid).brightness.map { "\(Int(($0 * 100).rounded()))%" } ?? "100%"
                r.lines.append("  Brightness: \(saved) · dimmed in software (\(channels[d.id] == nil ? "no DDC channel" : "DDC didn't answer"))")
            }
            entry["brightness"] = level ?? NSNull()
            entry["current"] = ["width": current.width, "height": current.height, "hiDPI": current.isHiDPI, "refresh": ModeModel.normalized(current.refresh), "variable": current.isVariable]
            entry["resolutions"] = outputs.map(\.description)
            entry["sizes"] = stops.map(\.key)
            entry["rates"] = rates.map(\.description)
            list.append(entry)
        }
        let zone = TimeZone.current.identifier
        let table = (try? String(contentsOfFile: "/usr/share/zoneinfo/zone.tab", encoding: .utf8)) ?? ""
        let place = Daylight.coordinates(of: zone, zoneTab: table)
        let sun = place.flatMap { Daylight.sunTimes(on: .now, at: $0, calendar: .current) }
        let suggestion = BrightnessSuggestion.at(.now, sun: sun, calendar: .current)
        let time = DateFormatter()
        time.timeStyle = .short
        r.lines.append("")
        r.lines.append("Time zone \(zone) · " + (place.map { String(format: "%.2f, %.2f", $0.latitude, $0.longitude) } ?? "place unknown, using the clock")
                       + (sun.map { " · sunrise \(time.string(from: $0.sunrise)), sunset \(time.string(from: $0.sunset))" } ?? "")
                       + " · mark now: \(suggestion.period.rawValue) \(Int(suggestion.level * 100))%")
        r.json = ["displays": list, "laptop": laptop, "lidClosed": BuiltInDisplay.lidClosed, "builtInID": builtIn ?? 0, "failures": r.failures]
        r.lines.append("")
        r.lines.append(r.failures == 0 ? "All checks passed." : "\(r.failures) check(s) failed.")
        return r
    }
}
