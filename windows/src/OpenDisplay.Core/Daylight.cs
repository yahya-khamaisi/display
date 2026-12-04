using System.Globalization;

namespace OpenDisplay.Core;

/// <summary>A place on Earth, in degrees. North and east are positive.</summary>
public readonly record struct Coordinates(double Latitude, double Longitude);

public readonly record struct SunTimes(DateTimeOffset Sunrise, DateTimeOffset Sunset);

public enum DayPeriod { Day, Evening, Night }

/// <summary>
/// The brightness that suits the time of day, shown as a mark on the Brightness slider.
/// Open Display moves each display to it once when a period starts; after that the slider is
/// the person's until the next period. The same as the macOS version.
/// </summary>
public readonly record struct BrightnessSuggestion(DayPeriod Period)
{
    /// <summary>Night starts at this local hour, or an hour after sunset if that's later.</summary>
    public const int NightHour = 22;

    /// <summary>0…1, the same scale as the slider.</summary>
    public double Level => Period switch
    {
        DayPeriod.Day => 0.8,
        DayPeriod.Evening => 0.5,
        _ => 0.3,
    };

    /// <summary>
    /// The period at <paramref name="date"/>. Day runs from sunrise to sunset, evening from sunset to 10 PM.
    /// Without sun times (unknown place, or no sunrise or sunset that day) it goes by the clock:
    /// day 7 AM–5 PM, evening until 10 PM.
    /// </summary>
    public static BrightnessSuggestion At(DateTimeOffset date, SunTimes? sun, TimeZoneInfo zone)
    {
        var local = TimeZoneInfo.ConvertTime(date, zone);
        var midnight = local.Date;
        var startOfDay = new DateTimeOffset(midnight, zone.GetUtcOffset(midnight));
        var night = startOfDay.AddHours(NightHour);
        if (sun is not { } s)
        {
            int hour = local.Hour;
            return new(hour >= 7 && hour < 17 ? DayPeriod.Day : hour >= 17 && hour < NightHour ? DayPeriod.Evening : DayPeriod.Night);
        }
        if (date >= s.Sunrise && date < s.Sunset) return new(DayPeriod.Day);
        var hourAfterSunset = s.Sunset.AddHours(1);
        var eveningEnd = night > hourAfterSunset ? night : hourAfterSunset;
        if (date >= s.Sunset && date < eveningEnd) return new(DayPeriod.Evening);
        return new(DayPeriod.Night);
    }

    /// <summary>
    /// Names the period this suggestion covers, such as "2026-12-04 evening". Night runs past
    /// midnight, so its early hours carry the date the night began.
    /// </summary>
    public string PeriodId(DateTimeOffset date, TimeZoneInfo zone)
    {
        var local = TimeZoneInfo.ConvertTime(date, zone).DateTime;
        if (Period == DayPeriod.Night && local.Hour < 12) local = local.AddDays(-1);
        return local.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) + " " + Period.ToString().ToLowerInvariant();
    }
}

public static class Daylight
{
    /// <summary>
    /// Sunrise and sunset on the local day (in <paramref name="zone"/>) that contains <paramref name="date"/>,
    /// from the sunrise equation (accurate to a minute or two). Null when the sun doesn't rise or doesn't set that day.
    /// </summary>
    public static SunTimes? SunTimes(DateTimeOffset date, Coordinates place, TimeZoneInfo zone)
    {
        const double rad = Math.PI / 180;
        var day = TimeZoneInfo.ConvertTime(date, zone).DateTime;
        var noonLocal = new DateTime(day.Year, day.Month, day.Day, 12, 0, 0, DateTimeKind.Unspecified);
        var noon = new DateTimeOffset(noonLocal, zone.GetUtcOffset(noonLocal));
        double julianNoon = (noon - DateTimeOffset.UnixEpoch).TotalSeconds / 86400 + 2440587.5;
        // The solar noon nearest local noon, counted in days since J2000.
        double n = Math.Round(julianNoon - 2451545.0 + place.Longitude / 360, MidpointRounding.AwayFromZero);
        double jStar = n - place.Longitude / 360 + 0.0008;
        double m = (357.5291 + 0.98560028 * jStar) % 360;
        double c = 1.9148 * Math.Sin(m * rad) + 0.0200 * Math.Sin(2 * m * rad) + 0.0003 * Math.Sin(3 * m * rad);
        double lambda = (m + c + 180 + 102.9372) % 360;
        double transit = 2451545.0 + jStar + 0.0053 * Math.Sin(m * rad) - 0.0069 * Math.Sin(2 * lambda * rad);
        double sinDecl = Math.Sin(lambda * rad) * Math.Sin(23.4397 * rad);
        double cosDecl = Math.Cos(Math.Asin(sinDecl));
        double cosHour = (Math.Sin(-0.833 * rad) - Math.Sin(place.Latitude * rad) * sinDecl) / (Math.Cos(place.Latitude * rad) * cosDecl);
        if (Math.Abs(cosHour) > 1) return null;
        double half = Math.Acos(cosHour) / rad / 360;
        return new SunTimes(Time(transit - half), Time(transit + half));
    }

    private static DateTimeOffset Time(double julian) =>
        DateTimeOffset.UnixEpoch.AddTicks((long)Math.Round((julian - 2440587.5) * 86400 * TimeSpan.TicksPerSecond));

    /// <summary>
    /// A time zone's place, from a tz database <c>zone.tab</c> ("IL  +314650+0351326  Asia/Jerusalem").
    /// It's the zone's main city: close enough for sunrise and sunset, and no location access needed.
    /// </summary>
    public static Coordinates? Coordinates(string zone, string zoneTab)
    {
        foreach (var raw in zoneTab.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            var line = raw.TrimEnd('\r');   // a Windows checkout can turn the line ends into CRLF
            if (line.StartsWith('#')) continue;
            var fields = line.Split('\t', StringSplitOptions.RemoveEmptyEntries);
            if (fields.Length < 3 || fields[2] != zone) continue;
            return ParseIso6709(fields[1]);
        }
        return null;
    }

    private static readonly char[] Signs = ['+', '-'];

    /// <summary>"+314650+0351326" or "+5130-00007": latitude ±DDMM[SS], longitude ±DDDMM[SS].</summary>
    public static Coordinates? ParseIso6709(string s)
    {
        int split = s.Length > 0 ? s.IndexOfAny(Signs, 1) : -1;
        if (split < 0) return null;
        if (Value(s[..split], 2) is not { } lat || Value(s[split..], 3) is not { } lon) return null;
        return new Coordinates(lat, lon);
    }

    private static double? Value(string part, int degreeDigits)
    {
        if (part.Length == 0 || part[0] is not ('+' or '-')) return null;
        string digits = part[1..];
        if (!digits.All(char.IsAsciiDigit) || (digits.Length != degreeDigits + 2 && digits.Length != degreeDigits + 4)) return null;
        double Num(int start, int length) => int.Parse(digits.Substring(start, length), NumberStyles.None, CultureInfo.InvariantCulture);
        double v = Num(0, degreeDigits) + Num(degreeDigits, 2) / 60;
        if (digits.Length == degreeDigits + 4) v += Num(degreeDigits + 2, 2) / 3600;
        return part[0] == '-' ? -v : v;
    }

    // MARK: The local time zone

    private static readonly Lazy<string> Table = new(() =>
    {
        using var stream = typeof(Daylight).Assembly.GetManifestResourceStream("OpenDisplay.Core.zone.tab");
        if (stream is null) return "";
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    });

    /// <summary>The tz database's zone table (public domain), built in, so no system copy is needed.</summary>
    public static string ZoneTab => Table.Value;

    /// <summary>
    /// The names Windows' zone mapping (CLDR) still uses where zone.tab has a newer one,
    /// such as India Standard Time → Asia/Calcutta, which zone.tab lists as Asia/Kolkata.
    /// </summary>
    private static readonly Dictionary<string, string> Renamed = new()
    {
        ["Asia/Calcutta"] = "Asia/Kolkata",
        ["Asia/Katmandu"] = "Asia/Kathmandu",
        ["Asia/Rangoon"] = "Asia/Yangon",
        ["Asia/Saigon"] = "Asia/Ho_Chi_Minh",
        ["Asia/Dacca"] = "Asia/Dhaka",
        ["Asia/Ulan_Bator"] = "Asia/Ulaanbaatar",
        ["America/Buenos_Aires"] = "America/Argentina/Buenos_Aires",
        ["America/Indianapolis"] = "America/Indiana/Indianapolis",
        ["America/Louisville"] = "America/Kentucky/Louisville",
        ["America/Godthab"] = "America/Nuuk",
        ["Atlantic/Faeroe"] = "Atlantic/Faroe",
        ["Europe/Kiev"] = "Europe/Kyiv",
        ["Pacific/Enderbury"] = "Pacific/Kanton",
        ["Pacific/Truk"] = "Pacific/Chuuk",
        ["Pacific/Ponape"] = "Pacific/Pohnpei",
    };

    /// <summary>A time zone's tz database name ("Asia/Jerusalem"), also for a Windows zone ("Israel Standard Time"). Null when there's none.</summary>
    public static string? IanaId(TimeZoneInfo zone)
    {
        string? id = zone.HasIanaId ? zone.Id
            : TimeZoneInfo.TryConvertWindowsIdToIanaId(zone.Id, out var iana) ? iana
            : null;
        return id is not null && Renamed.TryGetValue(id, out var current) ? current : id;
    }

    /// <summary>Where a time zone is, from the built-in zone table. Null when it isn't listed (then the clock decides).</summary>
    public static Coordinates? CoordinatesOf(TimeZoneInfo zone) => IanaId(zone) is { } id ? Coordinates(id, ZoneTab) : null;

    /// <summary>Where this computer's time zone is. Null when it isn't listed (then the clock decides).</summary>
    public static Coordinates? LocalCoordinates() => CoordinatesOf(TimeZoneInfo.Local);

    /// <summary>The suggestion at <paramref name="date"/>, from sunrise and sunset where <paramref name="zone"/> is.</summary>
    public static BrightnessSuggestion Suggestion(DateTimeOffset date, TimeZoneInfo zone)
    {
        var sun = CoordinatesOf(zone) is { } place ? SunTimes(date, place, zone) : null;
        return BrightnessSuggestion.At(date, sun, zone);
    }
}
