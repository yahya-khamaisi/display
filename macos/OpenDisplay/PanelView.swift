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
    }
}

struct MainPage: View {
    @EnvironmentObject var model: AppModel

    var body: some View {
        header
        if let p = model.pending, p.tab == model.selectedTab { pendingBanner(p) }
        if model.tabs.count > 1 { picker }
        if let tab = model.tabs.first(where: { $0.id == model.selectedTab }) {
            if tab.isBuiltin && !model.builtInOn {
                offCard
            } else if let d = model.display(for: tab.id) {
                DisplayModule(display: d)
                ColorModule(display: d)
            }
            if tab.isBuiltin { builtInModule }
        }
        footer
    }

    private var header: some View {
        HStack(spacing: 8) {
            AppIconTile(size: 28)
            VStack(alignment: .leading, spacing: 0) {
                Text("Open Display").font(.system(size: 13, weight: .semibold))
                Text(model.summary).font(.system(size: 11)).foregroundStyle(.secondary)
            }
            Spacer()
        }
        .padding(.horizontal, 4)
        .frame(height: 32)
    }

    private func pendingBanner(_ p: PendingChange) -> some View {
        HStack(spacing: 8) {
            VStack(alignment: .leading, spacing: 1) {
                Text("Keep these settings?").fontWeight(.semibold)
                Text("Going back in \(p.secondsLeft) s").font(.system(size: 11)).foregroundStyle(.secondary).monospacedDigit()
            }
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

    private var picker: some View {
        Picker("Display", selection: $model.selectedTab) {
            ForEach(model.tabs) { Text($0.label).tag($0.id) }
        }
        .pickerStyle(.segmented)
        .labelsHidden()
        .controlSize(.large)
    }

    private var offCard: some View {
        VStack(spacing: 6) {
            Image(systemName: "laptopcomputer").font(.system(size: 26)).foregroundStyle(.secondary)
            Text("Built-in Display Is Off").fontWeight(.semibold)
            Text(offText).font(.system(size: 11)).foregroundStyle(.secondary).multilineTextAlignment(.center)
                .fixedSize(horizontal: false, vertical: true)
        }
        .frame(maxWidth: .infinity)
        .padding(.vertical, 20)
        .padding(.horizontal, 16)
        .background(.quinary, in: .rect(cornerRadius: Metrics.radius, style: .continuous))
    }

    private var offText: String {
        if model.lidClosed { return "The lid is closed. Open it to turn the built-in display on." }
        guard model.settings.autoOffBuiltIn, let name = model.monitorNames.first else { return "Switch it back on below." }
        return "It’s off because \(name) is connected, and comes back on when you unplug the monitor."
    }

    private var builtInModule: some View {
        Module {
            ToggleRow(title: "Built-in Display", subtitle: builtInSubtitle,
                      isOn: Binding(get: { model.builtInOn }, set: { model.setBuiltIn($0) }))
                .disabled((model.lidClosed && !model.builtInOn) || (model.builtInOn && !model.hasMonitor))
            ToggleRow(title: "Turn Off When a Monitor Connects", subtitle: "Comes back on when it’s unplugged",
                      isOn: Binding(get: { model.settings.autoOffBuiltIn }, set: { model.setAutoOff($0) }))
        }
    }

    private var builtInSubtitle: String {
        if model.builtInOn { return model.hasMonitor ? "On" : "On · the only display" }
        if model.lidClosed { return "Off · lid closed" }
        if model.settings.autoOffBuiltIn, let name = model.monitorNames.first { return "Off while \(name) is connected" }
        return "Off"
    }

    private var footer: some View {
        HStack(spacing: 2) {
            Button("Displays Settings…") { model.openDisplaysSettings() }
                .buttonStyle(.borderless)
                .foregroundStyle(.secondary)
                .font(.system(size: 12))
                .padding(.horizontal, 4)
            Spacer()
            FooterButton(symbol: "gearshape", label: "Settings") { model.page = .settings }
                .keyboardShortcut(",", modifiers: .command)
            FooterButton(symbol: "power", label: "Quit Open Display") { NSApp.terminate(nil) }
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
                        if pos.stop.isHiDPI { Tag(text: "HiDPI") }
                        Text(pos.stop.size.description).foregroundStyle(.secondary).monospacedDigit()
                    }
                    TickSlider(count: stops.count, index: index, label: "Size") { i in
                        if stops.indices.contains(i) { model.setStop(display, stops[i]) }
                    }
                    .frame(height: 26)
                    HStack {
                        Text("Larger Text")
                        Spacer()
                        Text("More Space")
                    }
                    .font(.system(size: 11)).foregroundStyle(.secondary)
                    Text(sizeNote(pos)).font(.system(size: 11)).foregroundStyle(.secondary)
                        .fixedSize(horizontal: false, vertical: true)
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

                VStack(alignment: .leading, spacing: 6) {
                    Text("Refresh Rate")
                    if rates.count > 1 {
                        Picker("Refresh Rate", selection: Binding(get: { pos.refresh }, set: { model.setRefresh(display, $0) })) {
                            ForEach(rates, id: \.self) { Text(ModeModel.refreshLabel($0)).tag($0) }
                        }
                        .pickerStyle(.segmented).labelsHidden()
                    } else {
                        Text(ModeModel.refreshLabel(pos.refresh)).foregroundStyle(.secondary)
                    }
                }
                .padding(.horizontal, Metrics.inset)
                .padding(.top, 4)
                .padding(.bottom, 8)
            }
        }
    }

    private func sizeNote(_ pos: ModePosition) -> String {
        if pos.output != display.model.native { return "Not native: the screen stretches it, so it looks soft" }
        if pos.stop.isHiDPI { return "HiDPI: drawn at \(pos.stop.backing) for sharp text" }
        return "Native: one pixel per point, the most space"
    }
}

/// Accurate Color for one display.
struct ColorModule: View {
    @EnvironmentObject var model: AppModel
    let display: Display

    var body: some View {
        let on = model.accurate(display)
        Module {
            ToggleRow(title: "Accurate Color",
                      subtitle: on ? "Matched to this \(kind) by macOS ColorSync" : "Off: macOS picks the profile",
                      isOn: Binding(get: { on }, set: { model.setAccurate(display, $0) }))
            if on {
                Row(title: "Profile", subtitle: model.comparing == display.id
                    ? "Showing colors without correction"
                    : "\(model.profileName(display)), made from the \(kind)") {
                    Button("Hold to Compare") {}
                        .buttonStyle(HoldButtonStyle { model.compare(display, pressing: $0) })
                        .help("Shows the colors without correction while you hold it")
                }
            }
        }
    }

    private var kind: String { display.isBuiltin ? "display" : "monitor" }
}

struct SettingsPage: View {
    @EnvironmentObject var model: AppModel

    var body: some View {
        PageHeader(title: "Settings") { model.page = .main }
        Module {
            ToggleRow(title: "Open at Login", isOn: Binding(get: { model.openAtLogin }, set: { model.setOpenAtLogin($0) }))
            ToggleRow(title: "Restore After Reconnect", subtitle: "Puts back size, resolution, refresh rate and color",
                      isOn: $model.settings.restoreOnReconnect)
        }
        Text("When Open Display quits, it turns the built-in display back on.")
            .font(.system(size: 11)).foregroundStyle(.secondary)
            .padding(.horizontal, Metrics.inset)
            .fixedSize(horizontal: false, vertical: true)
        HStack {
            Spacer()
            Button("Quit Open Display") { NSApp.terminate(nil) }
                .buttonStyle(.bordered).buttonBorderShape(.capsule)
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
