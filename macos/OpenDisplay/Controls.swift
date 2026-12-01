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
struct HoldButtonStyle: ButtonStyle {
    let onPress: (Bool) -> Void

    func makeBody(configuration: Configuration) -> some View {
        HoldLabel(configuration: configuration, onPress: onPress)
    }

    private struct HoldLabel: View {
        let configuration: ButtonStyleConfiguration
        let onPress: (Bool) -> Void

        var body: some View {
            configuration.label
                .font(.system(size: 12))
                .padding(.horizontal, 12)
                .frame(height: 24)
                .background(configuration.isPressed ? AnyShapeStyle(.tertiary) : AnyShapeStyle(.quaternary), in: Capsule())
                .contentShape(Capsule())
                .onChange(of: configuration.isPressed) { _, pressed in onPress(pressed) }
        }
    }
}
