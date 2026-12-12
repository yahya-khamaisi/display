import AppKit
import SwiftUI

/// The one menu-bar panel. Same layout and controls as the Windows flyout.
struct PanelView: View {
    @EnvironmentObject var model: AppModel

    var body: some View {
        PageScroll {
            switch model.page {
            case .main: MainPage()
            case .settings: SettingsPage()
            }
        }
        .frame(width: Metrics.width)
        .focusEffectDisabled()
        .onAppear { model.panelOpened() }
    }
}

struct MainPage: View {
    @EnvironmentObject var model: AppModel

    var body: some View {
        header
        if let p = model.pending, p.tab == model.selectedTab { pendingBanner(p) }
        if model.tabs.count > 1 { picker }
        if let tab = model.tabs.first(where: { $0.id == model.selectedTab }) {
            if !(tab.isBuiltin && !model.builtInOn), let d = model.display(for: tab.id) {
                BrightnessModule(display: d)
                DisplayModule(display: d)
                ColorModule(display: d)
            }
            if tab.isBuiltin { builtInModule }
        }
        footer
    }

    private var header: some View {
        Text("Display")
            .font(.system(size: 13, weight: .semibold))
            .padding(.horizontal, 4)
            .frame(height: 28)
    }

    private func pendingBanner(_ p: PendingChange) -> some View {
        HStack(spacing: 8) {
            Text("Keep Changes?").fontWeight(.semibold)
            Text("\(p.secondsLeft) s").foregroundStyle(.secondary).monospacedDigit()
            Spacer()
            Button("Revert") { model.revert() }
                .buttonStyle(.bordered).buttonBorderShape(.capsule).controlSize(.small)
            Button("Keep") { model.keep() }
                .buttonStyle(.borderedProminent).buttonBorderShape(.capsule).controlSize(.small)
                .keyboardShortcut(.defaultAction)
        }
        .padding(.vertical, 10)
        .padding(.horizontal, Metrics.inset)
        .background(.quinary, in: .rect(cornerRadius: Metrics.radius, style: .continuous))
        .accessibilityElement(children: .contain)
    }

    /// Tabs when their names fit the panel, a menu when they don't (many monitors, long names).
    private var picker: some View {
        let tabs = Picker("Display", selection: $model.selectedTab) {
            ForEach(model.tabs) { Text($0.label).tag($0.id) }
        }
        .labelsHidden()
        return ViewThatFits(in: .horizontal) {
            tabs.pickerStyle(.segmented).controlSize(.large)
            tabs.pickerStyle(.menu).frame(maxWidth: .infinity, alignment: .leading)
        }
    }

    /// One switch: off while a monitor is connected, back on when it's unplugged.
    private var builtInModule: some View {
        Module {
            ToggleRow(title: "Turn Off With a Monitor",
                      isOn: Binding(get: { model.settings.autoOffBuiltIn }, set: { model.setAutoOff($0) }))
                .help("Turns the built-in display off while a monitor is connected, and back on when it’s unplugged")
        }
    }

    private var footer: some View {
        HStack(spacing: 2) {
            Spacer()
            FooterButton(symbol: "display", label: "Displays Settings…") { model.openDisplaysSettings() }
            FooterButton(symbol: "gearshape", label: "Settings") { model.page = .settings }
                .keyboardShortcut(",", modifiers: .command)
            FooterButton(symbol: "power", label: "Quit Display") { NSApp.terminate(nil) }
                .keyboardShortcut("q", modifiers: .command)
        }
        .frame(height: 30)
    }
}

/// Size, Resolution and Refresh Rate for one display.
struct DisplayModule: View {
    @EnvironmentObject var model: AppModel
    let display: Display

    var body: some View {
        if let pos = display.position {
            let stops = display.model.stops(at: pos.output)
            let index = stops.firstIndex(of: pos.stop) ?? 0
            let rates = display.model.rates(at: pos.output, stop: pos.stop)
            Module {
                VStack(alignment: .leading, spacing: 4) {
                    HStack(spacing: 6) {
                        Text("Size")
                        Spacer()
                        if pos.output != display.model.native {
                            Image(systemName: "exclamationmark.triangle").foregroundStyle(.orange).help(sizeNote(pos))
                        } else if pos.stop.isHiDPI {
                            Tag(text: "HiDPI").help(sizeNote(pos))
                        }
                        Text(pos.stop.size.description).foregroundStyle(.secondary).monospacedDigit()
                    }
                    HStack(spacing: 8) {
                        Image(systemName: "textformat.size.larger").foregroundStyle(.secondary).help("Larger Text")
                        TickSlider(count: stops.count, index: index, label: "Size") { i in
                            if stops.indices.contains(i) { model.setStop(display, stops[i]) }
                        }
                        Image(systemName: "textformat.size.smaller").foregroundStyle(.secondary).help("More Space")
                    }
                    .frame(height: 26)
                }
                .padding(.horizontal, Metrics.inset)
                .padding(.top, 8)
                .padding(.bottom, 6)

                Row(title: "Resolution") {
                    Picker("Resolution", selection: Binding(get: { pos.output }, set: { model.setOutput(display, $0) })) {
                        ForEach(display.model.outputs(including: pos.output), id: \.self) { o in
                            Text(o.description + (o == display.model.native ? " (native)" : "")).tag(o)
                        }
                    }
                    .pickerStyle(.menu).labelsHidden().fixedSize()
                }

                // A menu, like Resolution: ProMotion or Variable first, then fixed rates, highest first.
                Row(title: "Refresh Rate") {
                    if rates.count > 1 {
                        Picker("Refresh Rate", selection: Binding(get: { pos.refresh }, set: { model.setRefresh(display, $0) })) {
                            ForEach(rates, id: \.self) { Text($0.description).tag($0) }
                        }
                        .pickerStyle(.menu).labelsHidden().fixedSize()
                    } else {
                        Text(pos.refresh.description).foregroundStyle(.secondary)
                    }
                }
                .padding(.bottom, 4)
            }
        }
    }

    private func sizeNote(_ pos: ModePosition) -> String {
        if pos.output != display.model.native { return "Not native: the screen stretches it, so it looks soft" }
        if pos.stop.isHiDPI { return "HiDPI: drawn at \(pos.stop.backing) for sharp text" }
        return "Native: one pixel per point, the most space"
    }
}

extension BrightnessSuggestion {
    /// How the panel names the period in tooltips.
    var periodName: String {
        switch period {
        case .day: "daytime"
        case .evening: "the evening"
        case .night: "night"
        }
    }
}

/// Brightness for one display. The mark under the slider shows the level that suits the
/// time of day. The model moves the slider there once per period; after that it's the person's.
struct BrightnessModule: View {
    @EnvironmentObject var model: AppModel
    let display: Display

    var body: some View {
        if let value = model.brightness[display.id] {
            // Redrawn every minute so the mark moves at sunset and at night.
            TimelineView(.periodic(from: .now, by: 60)) { context in
                let s = model.suggestion(at: context.date)
                Module {
                    VStack(alignment: .leading, spacing: 4) {
                        HStack {
                            Text("Brightness")
                            Spacer()
                            Text(percent(value)).foregroundStyle(.secondary).monospacedDigit()
                        }
                        HStack(spacing: 8) {
                            Image(systemName: "sun.min").foregroundStyle(.secondary)
                            Slider(value: Binding(get: { value }, set: { model.setBrightness(display, $0) }), in: 0...1)
                                .labelsHidden()
                                .accessibilityLabel("Brightness")
                                .accessibilityHint("\(percent(s.level)) suits \(s.periodName)")
                                .overlay { SuggestionMark(level: s.level) }
                                .help("The mark: \(percent(s.level)) for \(s.periodName)")
                            Image(systemName: "sun.max").foregroundStyle(.secondary)
                        }
                        .frame(height: 26)
                    }
                    .padding(.horizontal, Metrics.inset)
                    .padding(.top, 8)
                    .padding(.bottom, 10)
                }
            }
        }
    }

    private func percent(_ v: Double) -> String { "\(Int((v * 100).rounded()))%" }
}

/// A small mark under the slider's track at the suggested level.
private struct SuggestionMark: View {
    let level: Double
    /// The knob's half-width: the track's ends sit this far in from the slider's edges.
    private let inset: CGFloat = 10

    var body: some View {
        GeometryReader { g in
            Image(systemName: "arrowtriangle.up.fill")
                .font(.system(size: 6))
                .foregroundStyle(.tint)
                .position(x: inset + (g.size.width - 2 * inset) * level, y: g.size.height + 2)
        }
        .allowsHitTesting(false)
        .accessibilityHidden(true)
    }
}

/// Accurate Color for one display.
struct ColorModule: View {
    @EnvironmentObject var model: AppModel
    let display: Display

    var body: some View {
        let on = model.accurate(display)
        Module {
            Row(title: "Accurate Color") {
                Toggle("Accurate Color", isOn: Binding(get: { on }, set: { model.setAccurate(display, $0) }))
                    .toggleStyle(.switch).controlSize(.small).labelsHidden()
                    .help("Uses \(model.profileName(display)), made from the \(display.isBuiltin ? "display" : "monitor")")
            }
        }
    }
}

struct SettingsPage: View {
    @EnvironmentObject var model: AppModel

    var body: some View {
        PageHeader(title: "Settings") { model.page = .main }
        Module {
            ToggleRow(title: "Open at Login", isOn: Binding(get: { model.openAtLogin }, set: { model.setOpenAtLogin($0) }))
            ToggleRow(title: "Restore After Reconnect", isOn: $model.settings.restoreOnReconnect)
                .help("Puts back size, resolution, refresh rate and color when a display reconnects")
            ToggleRow(title: "Brightness by Time of Day", isOn: Binding(get: { model.settings.autoBrightness }, set: { model.setAutoBrightness($0) }))
                .help("Sets every display to the marked level when day, evening and night start")
        }
    }
}

/// Borderless 30pt icon button with a tooltip and spoken label.
struct FooterButton: View {
    let symbol: String
    let label: String
    let action: () -> Void

    var body: some View {
        Button(action: action) {
            Image(systemName: symbol).font(.system(size: 14)).frame(width: 30, height: 30).contentShape(Rectangle())
        }
        .buttonStyle(.borderless)
        .help(label)
        .accessibilityLabel(label)
    }
}
