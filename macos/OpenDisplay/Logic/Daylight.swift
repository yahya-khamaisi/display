import Foundation

/// A place on Earth, in degrees. North and east are positive.
struct Coordinates: Equatable {
    var latitude: Double
    var longitude: Double
}

/// The brightness that suits the time of day, shown as a mark on the Brightness slider.
/// Open Display moves each display to it once when a period starts; after that the slider
/// is the person's until the next period.
struct BrightnessSuggestion: Equatable {
    enum Period: String { case day, evening, night }

    let period: Period
    /// 0...1, the same scale as the slider.
    var level: Double { Self.levels[period]! }

    static let levels: [Period: Double] = [.day: 0.8, .evening: 0.5, .night: 0.3]
    /// Night starts at this local hour, or an hour after sunset if that's later.
    static let nightHour = 22

    /// The period at `date`. Day runs from sunrise to sunset, evening from sunset to 10 PM.
    /// Without sun times (unknown place, or no sunrise or sunset that day) it goes by the clock:
    /// day 7 AM–5 PM, evening until 10 PM.
    static func at(_ date: Date, sun: SunTimes?, calendar: Calendar) -> BrightnessSuggestion {
        let startOfDay = calendar.startOfDay(for: date)
        let night = calendar.date(byAdding: .hour, value: nightHour, to: startOfDay)!
        guard let sun else {
            let hour = calendar.component(.hour, from: date)
            return BrightnessSuggestion(period: hour >= 7 && hour < 17 ? .day : hour >= 17 && hour < nightHour ? .evening : .night)
        }
        if date >= sun.sunrise && date < sun.sunset { return BrightnessSuggestion(period: .day) }
        let eveningEnd = max(night, sun.sunset.addingTimeInterval(3600))
        if date >= sun.sunset && date < eveningEnd { return BrightnessSuggestion(period: .evening) }
        return BrightnessSuggestion(period: .night)
    }

    /// Names the period this suggestion covers, such as "2026-12-04 evening". Night runs past
    /// midnight, so its early hours carry the date the night began.
    func periodID(at date: Date, calendar: Calendar) -> String {
        var day = date
        if period == .night, calendar.component(.hour, from: date) < 12 {
            day = calendar.date(byAdding: .day, value: -1, to: date)!
        }
        let c = calendar.dateComponents([.year, .month, .day], from: day)
        return String(format: "%04d-%02d-%02d %@", c.year!, c.month!, c.day!, period.rawValue)
    }
}

struct SunTimes: Equatable {
    var sunrise: Date
    var sunset: Date
}

enum Daylight {
    /// Sunrise and sunset on the local day that contains `date`, from the sunrise equation
    /// (accurate to a minute or two). nil when the sun doesn't rise or doesn't set that day.
    static func sunTimes(on date: Date, at place: Coordinates, calendar: Calendar) -> SunTimes? {
        let rad = Double.pi / 180
        let noon = calendar.date(bySettingHour: 12, minute: 0, second: 0, of: date)!
        let julianNoon = noon.timeIntervalSince1970 / 86400 + 2440587.5
        // The solar noon nearest local noon, counted in days since J2000.
        let n = (julianNoon - 2451545.0 + place.longitude / 360).rounded()
        let jStar = n - place.longitude / 360 + 0.0008
        let m = (357.5291 + 0.98560028 * jStar).truncatingRemainder(dividingBy: 360)
        let c = 1.9148 * sin(m * rad) + 0.0200 * sin(2 * m * rad) + 0.0003 * sin(3 * m * rad)
        let lambda = (m + c + 180 + 102.9372).truncatingRemainder(dividingBy: 360)
        let transit = 2451545.0 + jStar + 0.0053 * sin(m * rad) - 0.0069 * sin(2 * lambda * rad)
        let sinDecl = sin(lambda * rad) * sin(23.4397 * rad)
        let cosDecl = cos(asin(sinDecl))
        let cosHour = (sin(-0.833 * rad) - sin(place.latitude * rad) * sinDecl) / (cos(place.latitude * rad) * cosDecl)
        guard abs(cosHour) <= 1 else { return nil }
        let half = acos(cosHour) / rad / 360
        func time(_ julian: Double) -> Date { Date(timeIntervalSince1970: (julian - 2440587.5) * 86400) }
        return SunTimes(sunrise: time(transit - half), sunset: time(transit + half))
    }

    /// A time zone's place, from a tz database `zone.tab` ("IL  +314650+0351326  Asia/Jerusalem").
    /// It's the zone's main city: close enough for sunrise and sunset, and no location access needed.
    static func coordinates(of zone: String, zoneTab: String) -> Coordinates? {
        for line in zoneTab.split(separator: "\n") where !line.hasPrefix("#") {
            let fields = line.split(separator: "\t")
            guard fields.count >= 3, fields[2] == zone else { continue }
            return parseISO6709(String(fields[1]))
        }
        return nil
    }

    /// "+314650+0351326" or "+5130-00007": latitude ±DDMM[SS], longitude ±DDDMM[SS].
    static func parseISO6709(_ s: String) -> Coordinates? {
        guard let split = s.dropFirst().firstIndex(where: { $0 == "+" || $0 == "-" }) else { return nil }
        func value(_ part: Substring, degreeDigits: Int) -> Double? {
            guard let sign = part.first, sign == "+" || sign == "-" else { return nil }
            let digits = part.dropFirst()
            guard digits.allSatisfy(\.isNumber), digits.count == degreeDigits + 2 || digits.count == degreeDigits + 4 else { return nil }
            let chars = Array(digits)
            func num(_ r: Range<Int>) -> Double { Double(String(chars[r]))! }
            var v = num(0..<degreeDigits) + num(degreeDigits..<degreeDigits + 2) / 60
            if chars.count == degreeDigits + 4 { v += num(degreeDigits + 2..<degreeDigits + 4) / 3600 }
            return sign == "-" ? -v : v
        }
        guard let lat = value(s[s.startIndex..<split], degreeDigits: 2),
              let lon = value(s[split...], degreeDigits: 3) else { return nil }
        return Coordinates(latitude: lat, longitude: lon)
    }
}
