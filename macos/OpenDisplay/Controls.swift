import AppKit
import SwiftUI

/// The system slider with tick marks that only lands on the ticks, as in System Settings.
/// It reports a new position when the drag ends, so modes don't flicker while dragging.
struct TickSlider: NSViewRepresentable {
    let count: Int
    let index: Int
    var label: String
    let onChange: (Int) -> Void

    func makeNSView(context: Context) -> NSSlider {
        let slider = NSSlider(value: 0, minValue: 0, maxValue: 1, target: context.coordinator, action: #selector(Coordinator.changed(_:)))
        slider.isContinuous = false
        slider.allowsTickMarkValuesOnly = true
        slider.tickMarkPosition = .below
        slider.controlSize = .regular
        slider.setAccessibilityLabel(label)
        return slider
    }

    func updateNSView(_ slider: NSSlider, context: Context) {
        context.coordinator.onChange = onChange
        slider.maxValue = Double(max(count - 1, 1))
        slider.numberOfTickMarks = max(count, 2)
        slider.isEnabled = count > 1
        slider.doubleValue = count > 1 ? Double(index) : 1
    }

    func makeCoordinator() -> Coordinator { Coordinator(onChange: onChange) }

    final class Coordinator: NSObject {
        var onChange: (Int) -> Void
        init(onChange: @escaping (Int) -> Void) { self.onChange = onChange }
        @objc func changed(_ sender: NSSlider) {
            log.notice("slider action value=\(sender.doubleValue)")
            onChange(Int(sender.doubleValue.rounded()))
        }
    }
}

/// A capsule button that reports press and release, for Hold to Compare.
///
/// AppKit tracks the press, so it lasts until the mouse button really goes up. A SwiftUI
/// button press doesn't: Compare switches the display's profile, the menu-bar panel redraws
/// for the new colours, and SwiftUI ends the press about a third of a second in.
struct HoldButton: View {
    let title: String
    var help: String
    let onPress: (Bool) -> Void
    @State private var pressed = false

    var body: some View {
        Text(title)
            .font(.system(size: 12))
            .padding(.horizontal, 12)
            .frame(height: 24)
            .background(pressed ? AnyShapeStyle(.tertiary) : AnyShapeStyle(.quaternary), in: Capsule())
            .overlay(PressTracker(help: help) { down in
                pressed = down
                onPress(down)
            })
            .accessibilityElement()
            .accessibilityLabel(title)
            .accessibilityHint(help)
            .accessibilityAddTraits(.isButton)
    }
}

private struct PressTracker: NSViewRepresentable {
    let help: String
    let onPress: (Bool) -> Void

    func makeNSView(context: Context) -> TrackingView { TrackingView() }

    func updateNSView(_ view: TrackingView, context: Context) {
        view.onPress = onPress
        view.toolTip = help
    }

    final class TrackingView: NSView {
        var onPress: ((Bool) -> Void)?

        override func acceptsFirstMouse(for event: NSEvent?) -> Bool { true }

        override func mouseDown(with event: NSEvent) {
            let report = onPress
            report?(true)
            // Waits for the mouse-up, even if the panel redraws or this view is replaced meanwhile.
            while let next = NSApp.nextEvent(matching: [.leftMouseUp, .leftMouseDragged], until: .distantFuture,
                                             inMode: .eventTracking, dequeue: true),
                  next.type != .leftMouseUp {}
            report?(false)
        }
    }
}
