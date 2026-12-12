import XCTest
@testable import OpenDisplayLogic

final class SettingsTests: XCTestCase {
    func testDefaults() {
        let s = AppSettings()
        XCTAssertTrue(s.autoOffBuiltIn)
        XCTAssertTrue(s.restoreOnReconnect)
        XCTAssertFalse(s.autoBrightness, "brightness by time of day is off unless turned on")
        XCTAssertTrue(s.prefs("anything").accurateColor, "accurate color is on unless turned off")
    }

    func testRoundTrip() throws {
        var s = AppSettings()
        s.autoOffBuiltIn = false
        s.autoBrightness = true
        s.builtInID = 1
        s.suggestedPeriod = "2026-12-04 evening"
        s.suggestedDisplays = ["A"]
        s.displays["A"] = DisplayPrefs(mode: SavedMode(width: 2048, height: 1152, hiDPI: true, refresh: 144, outputWidth: 2560, outputHeight: 1440), accurateColor: false, brightness: 0.45)
        let url = FileManager.default.temporaryDirectory.appendingPathComponent(UUID().uuidString).appendingPathComponent("config.json")
        try s.save(to: url)
        XCTAssertEqual(AppSettings.load(from: url), s)
    }

    func testMissingKeysUseDefaults() throws {
        let json = #"{"displays":{"A":{"mode":null}}}"#.data(using: .utf8)!
        let s = try JSONDecoder().decode(AppSettings.self, from: json)
        XCTAssertTrue(s.autoOffBuiltIn)
        XCTAssertFalse(s.autoBrightness)
        XCTAssertTrue(s.prefs("A").accurateColor)
        XCTAssertNil(s.prefs("A").brightness, "no software brightness until one is chosen")
    }

    func testSuggestionOncePerDisplayPerPeriod() {
        var s = AppSettings()
        XCTAssertTrue(s.takeSuggestion("2026-12-04 day", for: "A"), "first time in a period")
        XCTAssertFalse(s.takeSuggestion("2026-12-04 day", for: "A"), "then the person's level stands")
        XCTAssertTrue(s.takeSuggestion("2026-12-04 day", for: "B"), "another display still gets it")
        XCTAssertTrue(s.takeSuggestion("2026-12-04 evening", for: "A"), "a new period starts over")
        XCTAssertEqual(s.suggestedDisplays, ["A"])
    }

    func testUnreadableFileGivesDefaults() throws {
        let url = FileManager.default.temporaryDirectory.appendingPathComponent(UUID().uuidString + ".json")
        try Data("not json".utf8).write(to: url)
        XCTAssertEqual(AppSettings.load(from: url), AppSettings())
    }
}

final class BuiltInRuleTests: XCTestCase {
    private func action(switchOn: Bool, monitor: Bool, builtInOn: Bool, byUs: Bool, lid: Bool = false) -> BuiltInAction {
        builtInAction(autoOff: switchOn, hasMonitor: monitor, builtInOn: builtInOn, turnedOffByUs: byUs, lidClosed: lid)
    }

    func testTurnsOffWhenAMonitorConnects() {
        XCTAssertEqual(action(switchOn: true, monitor: true, builtInOn: true, byUs: false), .turnOff)
    }

    func testAlreadyOffWithAMonitorNeedsNothing() {
        XCTAssertEqual(action(switchOn: true, monitor: true, builtInOn: false, byUs: true), .none)
    }

    func testComesBackWhenTheMonitorIsUnplugged() {
        XCTAssertEqual(action(switchOn: true, monitor: false, builtInOn: false, byUs: true), .turnOn)
    }

    func testComesBackWhenTheSwitchGoesOff() {
        XCTAssertEqual(action(switchOn: false, monitor: true, builtInOn: false, byUs: true), .turnOn)
    }

    func testSwitchOffLeavesAnOnDisplayAlone() {
        XCTAssertEqual(action(switchOn: false, monitor: true, builtInOn: true, byUs: false), .none)
    }

    func testNeverTurnsOffTheOnlyScreen() {
        XCTAssertEqual(action(switchOn: true, monitor: false, builtInOn: true, byUs: false), .none)
    }

    func testComesBackWhenTheLastMonitorIsUnpluggedWhoeverTurnedItOff() {
        XCTAssertEqual(action(switchOn: true, monitor: false, builtInOn: false, byUs: false), .turnOn)
        XCTAssertEqual(action(switchOn: false, monitor: false, builtInOn: false, byUs: false), .turnOn)
    }

    func testDoesNotTouchADisplaySomeoneElseTurnedOffWhileAMonitorIsConnected() {
        XCTAssertEqual(action(switchOn: false, monitor: true, builtInOn: false, byUs: false), .none)
    }

    func testClosedLidStaysOff() {
        XCTAssertEqual(action(switchOn: true, monitor: false, builtInOn: false, byUs: true, lid: true), .none)
        XCTAssertEqual(action(switchOn: false, monitor: true, builtInOn: false, byUs: true, lid: true), .none)
    }
}
