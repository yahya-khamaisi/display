import XCTest
@testable import OpenDisplayLogic

final class SettingsTests: XCTestCase {
    func testDefaults() {
        let s = AppSettings()
        XCTAssertTrue(s.autoOffBuiltIn)
        XCTAssertTrue(s.restoreOnReconnect)
        XCTAssertTrue(s.prefs("anything").accurateColor, "accurate color is on unless turned off")
    }

    func testRoundTrip() throws {
        var s = AppSettings()
        s.autoOffBuiltIn = false
        s.builtInID = 1
        s.displays["A"] = DisplayPrefs(mode: SavedMode(width: 2048, height: 1152, hiDPI: true, refresh: 144, outputWidth: 2560, outputHeight: 1440), accurateColor: false, brightness: 0.45)
        let url = FileManager.default.temporaryDirectory.appendingPathComponent(UUID().uuidString).appendingPathComponent("config.json")
        try s.save(to: url)
        XCTAssertEqual(AppSettings.load(from: url), s)
    }

    func testMissingKeysUseDefaults() throws {
        let json = #"{"displays":{"A":{"mode":null}}}"#.data(using: .utf8)!
        let s = try JSONDecoder().decode(AppSettings.self, from: json)
        XCTAssertTrue(s.autoOffBuiltIn)
        XCTAssertTrue(s.prefs("A").accurateColor)
        XCTAssertNil(s.prefs("A").brightness, "no software brightness until one is chosen")
    }

    func testUnreadableFileGivesDefaults() throws {
        let url = FileManager.default.temporaryDirectory.appendingPathComponent(UUID().uuidString + ".json")
        try Data("not json".utf8).write(to: url)
        XCTAssertEqual(AppSettings.load(from: url), AppSettings())
    }
}

final class BuiltInRuleTests: XCTestCase {
    func testTurnsOffWhenAMonitorConnects() {
        XCTAssertEqual(builtInAction(autoOff: true, overridden: false, hasMonitor: true, builtInOn: true, turnedOffByUs: false, lidClosed: false), .turnOff)
    }

    func testLeavesItAloneWhenTheRuleIsOff() {
        XCTAssertEqual(builtInAction(autoOff: false, overridden: false, hasMonitor: true, builtInOn: true, turnedOffByUs: false, lidClosed: false), .none)
    }

    func testRespectsTurningItBackOnByHand() {
        XCTAssertEqual(builtInAction(autoOff: true, overridden: true, hasMonitor: true, builtInOn: true, turnedOffByUs: false, lidClosed: false), .none)
    }

    func testComesBackWhenTheMonitorIsUnplugged() {
        XCTAssertEqual(builtInAction(autoOff: true, overridden: false, hasMonitor: false, builtInOn: false, turnedOffByUs: true, lidClosed: false), .turnOn)
    }

    func testComesBackEvenIfTheRuleWasTurnedOffMeanwhile() {
        XCTAssertEqual(builtInAction(autoOff: false, overridden: false, hasMonitor: false, builtInOn: false, turnedOffByUs: true, lidClosed: false), .turnOn)
    }

    func testDoesNotTouchADisplaySomeoneElseTurnedOff() {
        XCTAssertEqual(builtInAction(autoOff: true, overridden: false, hasMonitor: false, builtInOn: false, turnedOffByUs: false, lidClosed: false), .none)
    }

    func testClosedLidStaysOff() {
        XCTAssertEqual(builtInAction(autoOff: true, overridden: false, hasMonitor: false, builtInOn: false, turnedOffByUs: true, lidClosed: true), .none)
    }

    func testAlreadyOffWithAMonitorNeedsNothing() {
        XCTAssertEqual(builtInAction(autoOff: true, overridden: false, hasMonitor: true, builtInOn: false, turnedOffByUs: true, lidClosed: false), .none)
    }
}
