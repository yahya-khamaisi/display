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

/// The Open Display icon (a display outline on a tile), drawn so the panel shows the
/// light or dark version with the system appearance, like the app icon does.
struct AppIconTile: View {
    @Environment(\.colorScheme) private var scheme
    var size: CGFloat = 28

    var body: some View {
        let dark = scheme == .dark
        let unit = size / 1024
        ZStack {
            RoundedRectangle(cornerRadius: 230 * unit, style: .continuous)
                .fill(LinearGradient(colors: dark ? IconColors.darkTile : IconColors.lightTile, startPoint: .top, endPoint: .bottom))
            RoundedRectangle(cornerRadius: 230 * unit, style: .continuous)
                .strokeBorder(Color.black.opacity(dark ? 0 : 0.08), lineWidth: 0.5)
            DisplayGlyph()
                .stroke(dark ? IconColors.darkGlyph : IconColors.lightGlyph,
                        style: StrokeStyle(lineWidth: 64 * unit, lineCap: .round, lineJoin: .round))
        }
        .frame(width: size, height: size)
        .accessibilityHidden(true)
    }
}

enum IconColors {
    // Same values as AppIcon.icon and the Windows icon (#FFFFFF→#DFE3EA / #4A4E5B→#1A1C21).
    static let lightTile = [Color(red: 1, green: 1, blue: 1), Color(red: 0.875, green: 0.890, blue: 0.918)]
    static let darkTile = [Color(red: 0.290, green: 0.306, blue: 0.357), Color(red: 0.102, green: 0.110, blue: 0.129)]
    static let lightGlyph = Color(red: 0.169, green: 0.184, blue: 0.220)
    static let darkGlyph = Color(red: 0.925, green: 0.933, blue: 0.953)
}

/// A display outline with its stand, on a 1024-unit square (the app icon's grid).
struct DisplayGlyph: Shape {
    func path(in rect: CGRect) -> Path {
        let s = rect.width / 1024
        var p = Path()
        p.addRoundedRect(in: CGRect(x: 212 * s, y: 262 * s, width: 600 * s, height: 400 * s),
                         cornerSize: CGSize(width: 60 * s, height: 60 * s), style: .continuous)
        p.move(to: CGPoint(x: 512 * s, y: 690 * s))
        p.addLine(to: CGPoint(x: 512 * s, y: 752 * s))
        p.move(to: CGPoint(x: 392 * s, y: 770 * s))
        p.addLine(to: CGPoint(x: 632 * s, y: 770 * s))
        return p.offsetBy(dx: rect.minX, dy: rect.minY)
    }
}
