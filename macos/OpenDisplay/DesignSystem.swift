import AppKit
import SwiftUI

/// One spacing system for every page (4pt grid), carried over from Lucent.
enum Metrics {
    static let width: CGFloat = 340
    static let pad: CGFloat = 12          // panel edge
    static let gap: CGFloat = 8           // between modules
    static let radius: CGFloat = 16       // module corners
    static let row: CGFloat = 30          // single-line row
    static let tallRow: CGFloat = 44      // two-line row
    static let inset: CGFloat = 12        // row content inset inside a module
    /// Tallest the panel gets before its content scrolls.
    static var maxHeight: CGFloat { min(760, (NSScreen.main?.visibleFrame.height ?? 800) - 40) }
}

/// A rounded group of rows, like a Control Center module.
struct Module<Content: View>: View {
    var padded = false
    @ViewBuilder var content: Content

    var body: some View {
        VStack(alignment: .leading, spacing: 0) { content }
            .padding(.vertical, padded ? Metrics.inset : 4)
            .padding(.horizontal, padded ? Metrics.inset : 0)
            .frame(maxWidth: .infinity, alignment: .leading)
            .background(.quinary, in: .rect(cornerRadius: Metrics.radius, style: .continuous))
    }
}

/// Label on the left, any control on the right.
struct Row<Trailing: View>: View {
    let title: String
    var subtitle: String? = nil
    @ViewBuilder var trailing: Trailing

    var body: some View {
        HStack(spacing: 8) {
            VStack(alignment: .leading, spacing: 1) {
                Text(title).lineLimit(1)
                if let subtitle {
                    Text(subtitle).font(.system(size: 11)).foregroundStyle(.secondary).lineLimit(2)
                        .fixedSize(horizontal: false, vertical: true)
                }
            }
            Spacer(minLength: 8)
            trailing
        }
        .padding(.horizontal, Metrics.inset)
        .padding(.vertical, subtitle == nil ? 0 : 5)
        .frame(minHeight: subtitle == nil ? Metrics.row + 6 : Metrics.tallRow)
    }
}

struct ToggleRow: View {
    let title: String
    var subtitle: String? = nil
    @Binding var isOn: Bool

    var body: some View {
        Row(title: title, subtitle: subtitle) {
            Toggle(title, isOn: $isOn).toggleStyle(.switch).controlSize(.small).labelsHidden()
        }
    }
}

/// A small grey tag, such as "HiDPI".
struct Tag: View {
    let text: String
    var body: some View {
        Text(text)
            .font(.system(size: 10, weight: .semibold))
            .foregroundStyle(.secondary)
            .padding(.horizontal, 5)
            .padding(.vertical, 1)
            .background(.quaternary, in: .rect(cornerRadius: 5, style: .continuous))
    }
}

/// Page title row with a back button.
struct PageHeader: View {
    let title: String
    let back: () -> Void

    var body: some View {
        HStack(spacing: 8) {
            Button(action: back) {
                Image(systemName: "chevron.left").font(.system(size: 11, weight: .semibold)).frame(width: 14, height: 14)
            }
            .buttonStyle(.bordered)
            .buttonBorderShape(.circle)
            .keyboardShortcut(.cancelAction)
            .help("Back")
            .accessibilityLabel("Back")
            Text(title).font(.system(size: 13, weight: .semibold))
            Spacer()
        }
        .frame(height: 32)
    }
}

/// Scrolls only when the page is taller than the screen allows; otherwise sizes to fit.
struct PageScroll<Content: View>: View {
    @ViewBuilder var content: Content
    @State private var height: CGFloat = 400

    var body: some View {
        ScrollView(.vertical) {
            VStack(alignment: .leading, spacing: Metrics.gap) { content }
                .padding(Metrics.pad)
                .background(GeometryReader { g in
                    Color.clear.preference(key: HeightKey.self, value: g.size.height)
                })
        }
        .scrollIndicators(.automatic)
        .scrollBounceBehavior(.basedOnSize)
        .frame(height: min(height, Metrics.maxHeight))
        .onPreferenceChange(HeightKey.self) { h in height = h }
    }
}

private struct HeightKey: PreferenceKey {
    static let defaultValue: CGFloat = 0
    static func reduce(value: inout CGFloat, nextValue: () -> CGFloat) { value = max(value, nextValue()) }
}
