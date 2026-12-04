import XCTest
@testable import OpenDisplayLogic

/// Modes macOS reports for an ASUS VG27AQE5A (2560 × 1440, 144 Hz) on an Apple silicon Mac.
private let asus: [RawMode] = {
    // (points w, h, pixels w, h, Hz, native flag)
    let rows: [(Int, Int, Int, Int, Double, Bool)] = [
        (2560, 1440, 2560, 1440, 144, true), (2560, 1440, 2560, 1440, 120, true), (2560, 1440, 2560, 1440, 60, true),
        (2048, 1152, 2048, 1152, 144, false), (2048, 1152, 4096, 2304, 144, false), (2048, 1152, 2048, 1152, 120, false),
        (2048, 1152, 2048, 1152, 60, false),
        (1920, 1080, 1920, 1080, 144, false), (1920, 1080, 1920, 1080, 120, false), (1920, 1080, 1920, 1080, 100, false),
        (1920, 1080, 3840, 2160, 60, false), (1920, 1080, 1920, 1080, 60, false), (1920, 1080, 3840, 2160, 50, false),
        (1600, 900, 1600, 900, 144, false), (1600, 1200, 1600, 1200, 144, false), (1600, 900, 1600, 900, 60, false),
        (1280, 720, 2560, 1440, 144, true), (1280, 720, 1280, 720, 144, false), (1280, 720, 2560, 1440, 60, true),
        (1280, 720, 1280, 720, 60, false), (1024, 576, 2048, 1152, 144, false), (1024, 576, 1024, 576, 60, false),
        (960, 540, 1920, 1080, 60, false), (800, 600, 1600, 1200, 60, false), (800, 600, 800, 600, 60, false)
    ]
    return rows.enumerated().map { i, r in
        RawMode(width: r.0, height: r.1, pixelWidth: r.2, pixelHeight: r.3, refresh: r.4, isNative: r.5, id: Int32(i + 1))
    }
}()

/// A 14-inch MacBook Pro panel (3024 × 1964) with its notch-letterboxed twins.
private let macBook: [RawMode] = {
    let rows: [(Int, Int, Int, Int, Double, Bool)] = [
        (1512, 982, 3024, 1964, 120, true), (1512, 982, 3024, 1964, 60, true), (1512, 945, 3024, 1890, 120, false),
        (1800, 1169, 3600, 2338, 120, false), (1800, 1125, 3600, 2250, 120, false),
        (1312, 848, 2624, 1696, 120, false), (1147, 745, 2294, 1490, 120, false),
        (3024, 1964, 3024, 1964, 120, false), (1512, 982, 1512, 982, 120, false)
    ]
    return rows.enumerated().map { i, r in
        RawMode(width: r.0, height: r.1, pixelWidth: r.2, pixelHeight: r.3, refresh: r.4, isNative: r.5, id: Int32(100 + i))
    }
}()

private func size(_ w: Int, _ h: Int) -> PixelSize { PixelSize(width: w, height: h) }

final class ModeModelTests: XCTestCase {
    func testNativeSizeComesFromTheNativeFlag() {
        XCTAssertEqual(ModeModel(modes: asus).native, size(2560, 1440))
        XCTAssertEqual(ModeModel(modes: macBook).native, size(3024, 1964))
    }

    func testNativeWithoutFlagFallsBackToLargestPlainMode() {
        let modes = asus.map { var m = $0; m.isNative = false; return m }
        XCTAssertEqual(ModeModel(modes: modes).native, size(2560, 1440))
    }

    func testHiDPIModesMapToTheSignalTheyActuallySend() {
        let model = ModeModel(modes: asus)
        let scaled = asus.first { $0.width == 2048 && $0.isHiDPI }!
        XCTAssertEqual(model.output(of: scaled), size(2560, 1440), "scaled HiDPI is drawn big, then fitted to the panel")
        let quarter = asus.first { $0.width == 1024 && $0.isHiDPI }!
        XCTAssertEqual(model.output(of: quarter), size(2048, 1152), "its drawing size is also a plain resolution")
        let plain = asus.first { $0.width == 1920 && !$0.isHiDPI }!
        XCTAssertEqual(model.output(of: plain), size(1920, 1080))
    }

    func testResolutionsAreNativeFirstAndSameShape() {
        let outs = ModeModel(modes: asus).outputs()
        XCTAssertEqual(outs.first, size(2560, 1440))
        XCTAssertFalse(outs.contains(size(1600, 1200)), "4:3 sizes don't fit a 16:9 panel")
        XCTAssertFalse(outs.contains(size(800, 600)))
        XCTAssertEqual(outs, [size(2560, 1440), size(2048, 1152), size(1920, 1080), size(1600, 900), size(1280, 720), size(1024, 576)])
    }

    func testCurrentResolutionIsAlwaysListed() {
        XCTAssertTrue(ModeModel(modes: asus).outputs(including: size(1600, 1200)).contains(size(1600, 1200)))
    }

    func testSizesAtNativeGoFromLargerTextToMoreSpace() {
        let stops = ModeModel(modes: asus).stops(at: size(2560, 1440))
        XCTAssertEqual(stops.map(\.size), [size(1280, 720), size(1920, 1080), size(2048, 1152), size(2560, 1440)])
        XCTAssertEqual(stops.map(\.isHiDPI), [true, true, true, false])
        XCTAssertEqual(stops[2].backing, size(4096, 2304))
    }

    func testNotchedPanelKeepsTheFullHeightSize() {
        let stops = ModeModel(modes: macBook).stops(at: size(3024, 1964))
        XCTAssertEqual(stops.map(\.size), [size(1147, 745), size(1312, 848), size(1512, 982), size(1800, 1169), size(3024, 1964)])
        XCTAssertTrue(stops[2].isHiDPI)
    }

    func testNativeSizeStaysOnePixelPerPointWhenA2xTwinExists() {
        // MonitorPanel also offers 2560 × 1440 drawn at 5120 × 2880 and fitted to the panel.
        var modes = asus
        modes.append(RawMode(width: 2560, height: 1440, pixelWidth: 5120, pixelHeight: 2880, refresh: 144, id: 500))
        modes.append(RawMode(width: 1600, height: 900, pixelWidth: 3200, pixelHeight: 1800, refresh: 144, id: 501))
        let stops = ModeModel(modes: modes).stops(at: size(2560, 1440))
        XCTAssertEqual(stops.map(\.size), [size(1280, 720), size(1600, 900), size(1920, 1080), size(2048, 1152), size(2560, 1440)])
        XCTAssertFalse(stops.last!.isHiDPI, "More Space is the panel's own pixels")
        XCTAssertTrue(stops[1].isHiDPI)
    }

    func testOtherShapesDontPushOutSizesOfTheScreensShape() {
        var modes = asus
        modes.append(RawMode(width: 1280, height: 960, pixelWidth: 2560, pixelHeight: 1920, refresh: 144, id: 600))
        modes.append(RawMode(width: 1600, height: 1200, pixelWidth: 3200, pixelHeight: 2400, refresh: 144, id: 601))
        let stops = ModeModel(modes: modes).stops(at: size(2560, 1440))
        XCTAssertEqual(stops.map(\.size), [size(1280, 720), size(1920, 1080), size(2048, 1152), size(2560, 1440)])
    }

    func testHiDPIWinsOverALowResolutionTwin() {
        // 1512 × 982 exists as HiDPI (at native) and as a plain 1512 × 982 signal: different resolutions.
        let model = ModeModel(modes: macBook)
        XCTAssertEqual(model.stops(at: size(1512, 982)).map(\.isHiDPI), [false])
    }

    func testRefreshRatesBelongToTheChosenSize() {
        let model = ModeModel(modes: asus)
        let stops = model.stops(at: size(2560, 1440))
        XCTAssertEqual(model.rates(at: size(2560, 1440), stop: stops[3]).map(\.hz), [144, 120, 60], "highest first")
        XCTAssertEqual(model.rates(at: size(2560, 1440), stop: stops[2]).map(\.hz), [144])
        XCTAssertEqual(model.rates(at: size(1920, 1080), stop: model.stops(at: size(1920, 1080)).last!).map(\.hz), [144, 120, 100, 60])
    }

    func testPositionOfTheCurrentMode() {
        let model = ModeModel(modes: asus)
        let current = asus.first { $0.width == 2048 && $0.isHiDPI }!
        let pos = model.position(of: current)!
        XCTAssertEqual(pos.output, size(2560, 1440))
        XCTAssertEqual(pos.stop.size, size(2048, 1152))
        XCTAssertEqual(pos.refresh, RefreshRate(144))
        XCTAssertEqual(ModeModel.scale(of: pos.stop, at: pos.output), 1.25, accuracy: 0.001)
    }

    func testLetterboxedModeMapsToTheClosestListedSize() {
        let model = ModeModel(modes: macBook)
        let letterboxed = macBook.first { $0.height == 945 }!
        XCTAssertEqual(model.position(of: letterboxed)?.stop.size, size(1512, 982))
    }

    func testModeLookupPicksTheClosestRate() {
        let model = ModeModel(modes: asus)
        let stop = model.stops(at: size(2560, 1440)).last!
        XCTAssertEqual(model.mode(output: size(2560, 1440), stop: stop, refresh: RefreshRate(120))?.refresh, 120)
        XCTAssertEqual(model.mode(output: size(2560, 1440), stop: stop, refresh: RefreshRate(130))?.refresh, 120)
    }

    func testKeepRate() {
        let r = { (hz: Double) in RefreshRate(hz) }
        let variable = RefreshRate(144, from: 48)
        XCTAssertEqual(ModeModel.keepRate([r(60), r(120), r(144)], preferring: r(120)), r(120))
        XCTAssertEqual(ModeModel.keepRate([r(60)], preferring: r(144)), r(60))
        XCTAssertEqual(ModeModel.keepRate([r(60), r(144)], preferring: r(100)), r(144), "falls back to the highest")
        XCTAssertEqual(ModeModel.keepRate([variable, r(144), r(60)], preferring: RefreshRate(144, from: 40)), variable, "variable stays variable")
        XCTAssertEqual(ModeModel.keepRate([variable, r(144), r(60)], preferring: r(100)), r(144), "fixed stays fixed")
        XCTAssertEqual(ModeModel.keepRate([variable], preferring: r(60)), variable, "the only rate left")
    }

    func testChangingResolutionKeepsThingsAboutAsBig() {
        let model = ModeModel(modes: asus)
        // 125% at 2560 → at 2048 × 1152 the closest is 1024 × 576 (200%) or 2048 (100%): 100% is closer.
        XCTAssertEqual(model.closestStop(at: size(2048, 1152), scale: 1.25)?.size, size(2048, 1152))
        XCTAssertEqual(model.closestStop(at: size(2048, 1152), scale: 2)?.size, size(1024, 576))
    }

    func testSavedModeRoundTrip() {
        let model = ModeModel(modes: asus)
        let m = asus.first { $0.width == 2048 && $0.isHiDPI }!
        let saved = model.saved(m)
        XCTAssertEqual(saved, SavedMode(width: 2048, height: 1152, hiDPI: true, refresh: 144, outputWidth: 2560, outputHeight: 1440, variable: false))
        XCTAssertEqual(model.mode(for: saved), m)
    }

    func testSavedModeThatNoLongerExists() {
        let gone = SavedMode(width: 3000, height: 2000, hiDPI: true, refresh: 60, outputWidth: 2560, outputHeight: 1440)
        XCTAssertNil(ModeModel(modes: asus).mode(for: gone))
    }

    func testRefreshLabels() {
        XCTAssertEqual(ModeModel.refreshLabel(144), "144 Hz")
        XCTAssertEqual(RefreshRate(144, from: 48).description, "Variable (48–144 Hz)")
        XCTAssertEqual(RefreshRate(120, from: 120, proMotion: true).description, "ProMotion")
        XCTAssertEqual(RefreshRate(120, proMotion: true).description, "120 Hz", "ProMotion is only ever a variable mode")
        XCTAssertEqual(ModeModel.refreshLabel(59.94), "59.94 Hz")
        XCTAssertEqual(ModeModel.refreshLabel(0), "60 Hz", "0 means the display didn't say: treat as 60")
    }

    func testEmptyModeList() {
        let model = ModeModel(modes: [])
        XCTAssertTrue(model.outputs().isEmpty)
        XCTAssertTrue(model.stops(at: size(2560, 1440)).isEmpty)
    }

    /// The ASUS VG27AQE5A at 2048 × 1152 HiDPI as MonitorPanel lists it, with Adaptive-Sync,
    /// and the MacBook Pro's built-in display with ProMotion (both read from the real displays).
    private var variableModes: [RawMode] {
        func m(_ w: Int, _ h: Int, _ hz: Double, _ id: Int32, from: Double? = nil, proMotion: Bool = false) -> RawMode {
            RawMode(width: w, height: h, pixelWidth: w * 2, pixelHeight: h * 2, refresh: hz, isNative: false, id: id,
                    isVariable: from != nil, minRefresh: from ?? 0, isProMotion: proMotion)
        }
        let native = { (hz: Double, id: Int32) in RawMode(width: 2560, height: 1440, pixelWidth: 2560, pixelHeight: 1440, refresh: hz, isNative: true, id: id) }
        return [m(2048, 1152, 144, 124, from: 48), m(2048, 1152, 144, 125), m(2048, 1152, 120, 126), m(2048, 1152, 60, 127),
                native(144, 128), native(60, 129)]
    }

    func testVariableRateComesFirstAndHasItsOwnMode() {
        let model = ModeModel(modes: variableModes)
        let current = variableModes[0]
        let pos = model.position(of: current)!
        let rates = model.rates(at: pos.output, stop: pos.stop)
        XCTAssertEqual(rates.map(\.description), ["Variable (48–144 Hz)", "144 Hz", "120 Hz", "60 Hz"])
        XCTAssertEqual(pos.refresh, rates[0])
        XCTAssertEqual(model.mode(output: pos.output, stop: pos.stop, refresh: rates[0])?.id, 124, "variable, not the fixed 144 Hz")
        XCTAssertEqual(model.mode(output: pos.output, stop: pos.stop, refresh: rates[1])?.id, 125, "fixed 144 Hz, not variable")
    }

    func testSavedVariableModeRoundTrip() {
        let model = ModeModel(modes: variableModes)
        let saved = model.saved(variableModes[0])
        XCTAssertEqual(saved.variable, true)
        XCTAssertEqual(model.mode(for: saved)?.id, 124)
        XCTAssertEqual(model.saved(variableModes[1]).variable, false)
        XCTAssertEqual(model.mode(for: model.saved(variableModes[1]))?.id, 125)
    }

    func testChoiceSavedBeforeVariableRatesKeepsTheCurrentKind() {
        let model = ModeModel(modes: variableModes)
        let legacy = SavedMode(width: 2048, height: 1152, hiDPI: true, refresh: 144, outputWidth: 2560, outputHeight: 1440)
        XCTAssertEqual(model.mode(for: legacy, current: variableModes[0])?.id, 124, "already there: no switch to fixed")
        XCTAssertEqual(model.mode(for: legacy, current: variableModes[1])?.id, 125)
        XCTAssertEqual(model.mode(for: legacy, current: variableModes[3])?.id, 125, "from another rate: the fixed one")
    }

    func testProMotionLabel() {
        let pro = RawMode(width: 1512, height: 982, pixelWidth: 3024, pixelHeight: 1964, refresh: 120, isNative: true, id: 54,
                          isVariable: true, minRefresh: 120, isProMotion: true)
        let fixed = RawMode(width: 1512, height: 982, pixelWidth: 3024, pixelHeight: 1964, refresh: 59.94, isNative: true, id: 56)
        let model = ModeModel(modes: [pro, fixed])
        let pos = model.position(of: pro)!
        XCTAssertEqual(model.rates(at: pos.output, stop: pos.stop).map(\.description), ["ProMotion", "59.94 Hz"])
        XCTAssertEqual(pos.refresh.description, "ProMotion")
    }
}
