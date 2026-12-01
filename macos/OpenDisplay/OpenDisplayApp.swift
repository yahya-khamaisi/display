import AppKit
import SwiftUI

/// Open Display lives in one menu-bar panel: no Dock icon, no windows.
@main
struct OpenDisplayApp: App {
    @NSApplicationDelegateAdaptor(AppDelegate.self) private var delegate
    @StateObject private var model = AppModel.shared

    init() {
        SelfTest.runIfRequested()
    }

    var body: some Scene {
        MenuBarExtra {
            PanelView().environmentObject(model)
        } label: {
            Image(systemName: "display")
                .accessibilityLabel("Open Display")
        }
        .menuBarExtraStyle(.window)
    }
}

final class AppDelegate: NSObject, NSApplicationDelegate {
    func applicationDidFinishLaunching(_ notification: Notification) {
        MainActor.assumeIsolated {
            AppModel.shared.start()
            #if DEBUG
            DesignPreview.runIfRequested()
            #endif
        }
    }

    func applicationWillTerminate(_ notification: Notification) {
        MainActor.assumeIsolated { AppModel.shared.stop() }
    }
}

#if DEBUG
/// `-preview main|settings [light|dark]` shows the panel in a borderless window so it can
/// be captured for design review without opening the menu bar.
enum DesignPreview {
    @MainActor static func runIfRequested() {
        let args = CommandLine.arguments
        guard let i = args.firstIndex(of: "-preview") else { return }
        // A regular app while previewing, so the window shows in the Dock and app switcher
        // and UI automation can reach it.
        NSApp.setActivationPolicy(.regular)
        if args.contains("dark") { NSApp.appearance = NSAppearance(named: .darkAqua) }
        if args.contains("light") { NSApp.appearance = NSAppearance(named: .aqua) }
        if i + 1 < args.count, args[i + 1] == "settings" { AppModel.shared.page = .settings }
        if let j = args.firstIndex(of: "-tab"), j + 1 < args.count { AppModel.shared.selectedTab = args[j + 1] }
        // `-brightness 45` sets the shown display's brightness once its method is known.
        if let j = args.firstIndex(of: "-brightness"), j + 1 < args.count, let percent = Double(args[j + 1]) {
            DispatchQueue.main.asyncAfter(deadline: .now() + 1.5) {
                let model = AppModel.shared
                if let d = model.display(for: model.selectedTab) { model.setBrightness(d, percent / 100) }
            }
        }
        let panel = GlassPanel(rootView: PanelView().environmentObject(AppModel.shared))
        panel.title = "Open Display preview"
        panel.showUnderMenuBar()
    }
}
#endif
