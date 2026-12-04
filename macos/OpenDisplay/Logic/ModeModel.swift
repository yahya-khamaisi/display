import Foundation

/// A width and height in pixels or points.
struct PixelSize: Hashable, Comparable, CustomStringConvertible {
    var width: Int
    var height: Int

    static func < (a: PixelSize, b: PixelSize) -> Bool {
        a.width * a.height != b.width * b.height ? a.width * a.height < b.width * b.height : a.width < b.width
    }

    var description: String { "\(width) × \(height)" }
    var aspect: Double { height == 0 ? 0 : Double(width) / Double(height) }
}

/// One display mode as the system reports it. `width`×`height` is what the desktop
/// looks like in points; `pixelWidth`×`pixelHeight` is what is drawn.
struct RawMode: Hashable {
    var width: Int
    var height: Int
    var pixelWidth: Int
    var pixelHeight: Int
    /// The rate, or the top of the range for a variable mode.
    var refresh: Double
    var isNative: Bool = false
    /// The system's own id for the mode (ioDisplayModeID on macOS).
    var id: Int32 = 0
    /// A variable mode lets the display change its rate by itself, down to `minRefresh`.
    var isVariable = false
    var minRefresh: Double = 0
    /// The built-in display's variable mode on a MacBook Pro.
    var isProMotion = false

    var isHiDPI: Bool { pixelWidth > width }
    var size: PixelSize { PixelSize(width: width, height: height) }
    var backing: PixelSize { PixelSize(width: pixelWidth, height: pixelHeight) }
    var rate: RefreshRate { RefreshRate(refresh, from: isVariable ? minRefresh : nil, proMotion: isProMotion) }
}

/// One entry in the Refresh Rate menu: a fixed rate, or a variable one the display changes by
/// itself (ProMotion on a MacBook Pro, Adaptive-Sync on a monitor), up to `hz`.
struct RefreshRate: Hashable, Comparable, CustomStringConvertible {
    var hz: Double
    /// The low end of a variable range; nil for a fixed rate.
    var minHz: Double?
    var isProMotion: Bool

    init(_ hz: Double, from minHz: Double? = nil, proMotion: Bool = false) {
        self.hz = ModeModel.normalized(hz)
        self.minHz = minHz.map(ModeModel.normalized)
        self.isProMotion = proMotion && minHz != nil
    }

    var isVariable: Bool { minHz != nil }

    /// The same kind of rate with the same top: what a saved choice or another size can keep.
    func matches(_ other: RefreshRate) -> Bool { hz == other.hz && isVariable == other.isVariable }

    /// Menu order, as in System Settings: the variable rate first, then the highest first.
    static func < (a: RefreshRate, b: RefreshRate) -> Bool {
        a.isVariable != b.isVariable ? a.isVariable : a.hz > b.hz
    }

    var description: String {
        if isProMotion { return "ProMotion" }
        if let minHz, minHz < hz { return "Variable (\(Self.number(minHz))–\(Self.number(hz)) Hz)" }
        if isVariable { return "Variable (\(Self.number(hz)) Hz)" }
        return "\(Self.number(hz)) Hz"
    }

    private static func number(_ hz: Double) -> String {
        hz.rounded() == hz ? String(format: "%.0f", hz) : String(format: "%.2f", hz)
    }
}

/// One "looks like" size the Size slider offers at a resolution.
struct SizeStop: Hashable {
    var size: PixelSize
    var isHiDPI: Bool
    var backing: PixelSize

    var key: String { "\(size.width)x\(size.height)" + (isHiDPI ? "@2x" : "") }
}

/// Where the current mode sits in the three controls.
struct ModePosition: Equatable {
    var output: PixelSize
    var stop: SizeStop
    var refresh: RefreshRate
}

/// Groups a display's modes the way Open Display shows them on both platforms:
/// Resolution (the signal the screen gets), then Size (how big things look), then Refresh rate.
///
/// On a Mac a HiDPI mode draws at twice its size and the result is scaled to the
/// resolution, so "Resolution 2560 × 1440, looks like 2048 × 1152" is the same choice
/// as "2560 × 1440 at 125%" on Windows.
struct ModeModel {
    let modes: [RawMode]
    /// The panel's own pixel size.
    let native: PixelSize
    private let lowRes: Set<PixelSize>

    init(modes: [RawMode]) {
        let usable = modes.filter { $0.width > 0 && $0.height > 0 && $0.pixelWidth > 0 && $0.pixelHeight > 0 }
        self.modes = usable
        let low = Set(usable.filter { !$0.isHiDPI }.map(\.size))
        lowRes = low
        let flagged = usable.filter(\.isNative).map(\.backing)
        native = flagged.max() ?? low.max() ?? PixelSize(width: 0, height: 0)
    }

    static func normalized(_ hz: Double) -> Double {
        hz <= 0 ? 60 : (hz * 100).rounded() / 100
    }

    static func refreshLabel(_ hz: Double) -> String { RefreshRate(hz).description }

    /// The signal a mode sends. A HiDPI mode whose drawing size is also offered as a
    /// plain resolution is sent at that resolution; every other HiDPI mode is scaled to
    /// the panel's native size.
    func output(of m: RawMode) -> PixelSize {
        guard m.isHiDPI else { return m.size }
        let b = m.backing
        if b < native && lowRes.contains(b) { return b }
        return native
    }

    /// Resolutions to offer: native first, then the rest with the panel's shape, largest
    /// first. The current one is always included.
    func outputs(including current: PixelSize? = nil) -> [PixelSize] {
        let shape = native.aspect
        var list = Set(modes.map(output(of:))).filter { $0 == native || abs($0.aspect - shape) < 0.02 }
        if let current { list.insert(current) }
        return list.sorted { a, b in
            if a == native { return true }
            if b == native { return false }
            return a > b
        }
    }

    /// Sizes at one resolution, from Larger Text (smallest) to More Space (largest).
    /// One per width: a HiDPI version wins over a low-resolution twin, except at the
    /// resolution's own size, where one pixel per point wins over drawing it at 2× and
    /// shrinking it. The taller one wins on notched panels (full height, not letterboxed).
    func stops(at output: PixelSize) -> [SizeStop] {
        var byWidth: [Int: SizeStop] = [:]
        // Only sizes with the screen's shape: a 4:3 size on a 16:9 panel just adds bars.
        // The tolerance still lets a notched panel's letterboxed twin through.
        for m in modes where self.output(of: m) == output && abs(m.size.aspect - output.aspect) < 0.08 {
            let stop = SizeStop(size: m.size, isHiDPI: m.isHiDPI, backing: m.backing)
            if let have = byWidth[m.width] {
                let preferPlain = m.width == output.width
                if have.isHiDPI != stop.isHiDPI {
                    if preferPlain ? !have.isHiDPI : have.isHiDPI { continue }
                } else if have.size.height >= stop.size.height {
                    continue
                }
            }
            byWidth[m.width] = stop
        }
        return byWidth.values.sorted { $0.size.width < $1.size.width }
    }

    private func matching(_ output: PixelSize, _ stop: SizeStop) -> [RawMode] {
        modes.filter { self.output(of: $0) == output && $0.size == stop.size && $0.isHiDPI == stop.isHiDPI }
    }

    /// Refresh rates for one size at one resolution, in menu order: the variable rate first,
    /// then the highest first.
    func rates(at output: PixelSize, stop: SizeStop) -> [RefreshRate] {
        Array(Set(matching(output, stop).map(\.rate))).sorted()
    }

    /// The mode for a choice: the same rate if there is one, otherwise the closest rate of the
    /// same kind (fixed or variable).
    func mode(output: PixelSize, stop: SizeStop, refresh: RefreshRate) -> RawMode? {
        let list = matching(output, stop)
        if let same = list.first(where: { $0.rate.matches(refresh) }) { return same }
        let sameKind = list.filter { $0.rate.isVariable == refresh.isVariable }
        return (sameKind.isEmpty ? list : sameKind).min { abs($0.rate.hz - refresh.hz) < abs($1.rate.hz - refresh.hz) }
    }

    /// The refresh rate to keep when the size or resolution changes: the same one if it's
    /// still offered, otherwise the highest of the same kind (variable stays variable), then
    /// the highest of any.
    static func keepRate(_ rates: [RefreshRate], preferring want: RefreshRate) -> RefreshRate {
        if let same = rates.first(where: { $0.matches(want) }) { return same }
        let highest = { (list: [RefreshRate]) in list.max { $0.hz < $1.hz } }
        return highest(rates.filter { $0.isVariable == want.isVariable }) ?? highest(rates) ?? want
    }

    /// The size at another resolution that keeps things about as big as they are now.
    func closestStop(at output: PixelSize, scale: Double) -> SizeStop? {
        stops(at: output).min {
            abs(Double(output.width) / Double($0.size.width) - scale) < abs(Double(output.width) / Double($1.size.width) - scale)
        }
    }

    /// How much bigger than one-pixel-per-point a size looks at a resolution (1.25 = 125%).
    static func scale(of stop: SizeStop, at output: PixelSize) -> Double {
        stop.size.width == 0 ? 1 : Double(output.width) / Double(stop.size.width)
    }

    /// Where a mode sits. A mode the controls don't list (such as a letterboxed notch
    /// size) maps to the closest listed size.
    func position(of m: RawMode) -> ModePosition? {
        let out = output(of: m)
        let list = stops(at: out)
        guard !list.isEmpty else { return nil }
        let stop = list.first { $0.size == m.size && $0.isHiDPI == m.isHiDPI }
            ?? list.min { abs($0.size.width - m.width) < abs($1.size.width - m.width) }!
        return ModePosition(output: out, stop: stop, refresh: m.rate)
    }

    /// The mode a saved choice refers to, if the display still offers it. A choice saved
    /// before Open Display told fixed and variable rates apart matches either kind, so it
    /// keeps the current mode when that has the saved rate.
    func mode(for saved: SavedMode, current: RawMode? = nil) -> RawMode? {
        let out = PixelSize(width: saved.outputWidth, height: saved.outputHeight)
        guard let stop = stops(at: out).first(where: { $0.size.width == saved.width && $0.size.height == saved.height && $0.isHiDPI == saved.hiDPI }) else { return nil }
        if saved.variable == nil, let current, position(of: current) == ModePosition(output: out, stop: stop, refresh: current.rate),
           current.rate.hz == Self.normalized(saved.refresh) {
            return current
        }
        return mode(output: out, stop: stop, refresh: RefreshRate(saved.refresh, from: saved.variable == true ? saved.refresh : nil))
    }

    func saved(_ m: RawMode) -> SavedMode {
        let out = output(of: m)
        return SavedMode(width: m.width, height: m.height, hiDPI: m.isHiDPI, refresh: Self.normalized(m.refresh),
                         outputWidth: out.width, outputHeight: out.height, variable: m.isVariable)
    }
}
