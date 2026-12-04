import XCTest
@testable import OpenDisplayLogic

final class DaylightTests: XCTestCase {
    private func calendar(_ zone: String) -> Calendar {
        var c = Calendar(identifier: .gregorian)
        c.timeZone = TimeZone(identifier: zone)!
        return c
    }

    private func date(_ s: String, _ zone: String) -> Date {
        let f = DateFormatter()
        f.locale = Locale(identifier: "en_US_POSIX")
        f.timeZone = TimeZone(identifier: zone)
        f.dateFormat = "yyyy-MM-dd HH:mm"
        return f.date(from: s)!
    }

    /// Within a few minutes of published times: the place is the time zone's main city.
    private func assertSun(_ zone: String, _ place: Coordinates, day: String, rise: String, set: String,
                           file: StaticString = #filePath, line: UInt = #line) {
        let cal = calendar(zone)
        guard let sun = Daylight.sunTimes(on: date("\(day) 12:00", zone), at: place, calendar: cal) else {
            return XCTFail("no sunrise or sunset", file: file, line: line)
        }
        XCTAssertEqual(sun.sunrise.timeIntervalSince1970, date("\(day) \(rise)", zone).timeIntervalSince1970, accuracy: 180, "sunrise", file: file, line: line)
        XCTAssertEqual(sun.sunset.timeIntervalSince1970, date("\(day) \(set)", zone).timeIntervalSince1970, accuracy: 180, "sunset", file: file, line: line)
    }

    /// Expected times are NOAA's (its solar calculator), which matches published tables.
    func testSunTimes() {
        assertSun("Europe/London", Coordinates(latitude: 51.508, longitude: -0.125), day: "2024-06-21", rise: "04:43", set: "21:21")
        assertSun("America/New_York", Coordinates(latitude: 40.714, longitude: -74.006), day: "2024-03-20", rise: "06:58", set: "19:09")
        assertSun("Asia/Jerusalem", Coordinates(latitude: 31.781, longitude: 35.224), day: "2026-12-01", rise: "06:21", set: "16:35")
        assertSun("Australia/Sydney", Coordinates(latitude: -33.867, longitude: 151.217), day: "2024-12-21", rise: "05:41", set: "20:05")
    }

    func testNoSunriseOrSunset() {
        let svalbard = Coordinates(latitude: 78.22, longitude: 15.65)
        let cal = calendar("Arctic/Longyearbyen")
        XCTAssertNil(Daylight.sunTimes(on: date("2024-12-21 12:00", "Arctic/Longyearbyen"), at: svalbard, calendar: cal), "polar night")
        XCTAssertNil(Daylight.sunTimes(on: date("2024-06-21 12:00", "Arctic/Longyearbyen"), at: svalbard, calendar: cal), "midnight sun")
    }

    func testZoneTab() {
        let tab = """
        # comment
        GB\t+513030-0000731\tEurope/London
        IL\t+314650+0351326\tAsia/Jerusalem
        US\t+404251-0740023\tAmerica/New_York\tEastern (most areas)
        AU\t-3352+15113\tAustralia/Sydney\tNew South Wales (most areas)
        """
        let jerusalem = Daylight.coordinates(of: "Asia/Jerusalem", zoneTab: tab)!
        XCTAssertEqual(jerusalem.latitude, 31 + 46.0 / 60 + 50.0 / 3600, accuracy: 1e-9)
        XCTAssertEqual(jerusalem.longitude, 35 + 13.0 / 60 + 26.0 / 3600, accuracy: 1e-9)
        let london = Daylight.coordinates(of: "Europe/London", zoneTab: tab)!
        XCTAssertEqual(london.longitude, -(7.0 / 60 + 31.0 / 3600), accuracy: 1e-9)
        let sydney = Daylight.coordinates(of: "Australia/Sydney", zoneTab: tab)!
        XCTAssertEqual(sydney.latitude, -(33 + 52.0 / 60), accuracy: 1e-9)
        XCTAssertEqual(sydney.longitude, 151 + 13.0 / 60, accuracy: 1e-9)
        XCTAssertNil(Daylight.coordinates(of: "US/Pacific", zoneTab: tab))
        XCTAssertNil(Daylight.parseISO6709("+31+035"))
    }

    func testSuggestionFollowsTheSun() {
        let zone = "Asia/Jerusalem"
        let cal = calendar(zone)
        let sun = SunTimes(sunrise: date("2026-12-01 06:16", zone), sunset: date("2026-12-01 16:37", zone))
        func period(_ time: String) -> BrightnessSuggestion.Period {
            BrightnessSuggestion.at(date("2026-12-01 \(time)", zone), sun: sun, calendar: cal).period
        }
        XCTAssertEqual(period("05:00"), .night)
        XCTAssertEqual(period("06:16"), .day)
        XCTAssertEqual(period("16:36"), .day)
        XCTAssertEqual(period("16:37"), .evening)
        XCTAssertEqual(period("21:59"), .evening)
        XCTAssertEqual(period("22:00"), .night)
        XCTAssertEqual(period("23:30"), .night)
        XCTAssertEqual(BrightnessSuggestion(period: .day).level, 0.8)
        XCTAssertEqual(BrightnessSuggestion(period: .evening).level, 0.5)
        XCTAssertEqual(BrightnessSuggestion(period: .night).level, 0.3)
    }

    func testLateSunsetKeepsAnHourOfEvening() {
        let zone = "Europe/Oslo"
        let cal = calendar(zone)
        let sun = SunTimes(sunrise: date("2024-06-21 03:54", zone), sunset: date("2024-06-21 22:44", zone))
        XCTAssertEqual(BrightnessSuggestion.at(date("2024-06-21 22:30", zone), sun: sun, calendar: cal).period, .day)
        XCTAssertEqual(BrightnessSuggestion.at(date("2024-06-21 23:30", zone), sun: sun, calendar: cal).period, .evening)
        XCTAssertEqual(BrightnessSuggestion.at(date("2024-06-21 23:50", zone), sun: sun, calendar: cal).period, .night)
    }

    func testClockWithoutSunTimes() {
        let zone = "UTC"
        let cal = calendar(zone)
        func period(_ time: String) -> BrightnessSuggestion.Period {
            BrightnessSuggestion.at(date("2024-01-10 \(time)", zone), sun: nil, calendar: cal).period
        }
        XCTAssertEqual(period("06:59"), .night)
        XCTAssertEqual(period("07:00"), .day)
        XCTAssertEqual(period("17:00"), .evening)
        XCTAssertEqual(period("22:00"), .night)
    }

    func testPeriodIDsNameEachPeriodOnce() {
        let zone = "Asia/Jerusalem"
        let cal = calendar(zone)
        let sun = Daylight.sunTimes(on: date("2026-12-01 12:00", zone), at: Coordinates(latitude: 31.78, longitude: 35.22), calendar: cal)
        func id(_ when: String) -> String {
            let d = date(when, zone)
            let nextSun = Daylight.sunTimes(on: d, at: Coordinates(latitude: 31.78, longitude: 35.22), calendar: cal)
            return BrightnessSuggestion.at(d, sun: nextSun ?? sun, calendar: cal).periodID(at: d, calendar: cal)
        }
        XCTAssertEqual(id("2026-12-01 09:00"), "2026-12-01 day")
        XCTAssertEqual(id("2026-12-01 18:00"), "2026-12-01 evening")
        XCTAssertEqual(id("2026-12-01 23:00"), "2026-12-01 night")
        XCTAssertEqual(id("2026-12-02 03:00"), "2026-12-01 night", "a night keeps the date it began past midnight")
        XCTAssertEqual(id("2026-12-02 09:00"), "2026-12-02 day")
    }
}
