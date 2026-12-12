using System.Globalization;
using OpenDisplay.Core;
using Xunit;
using static OpenDisplay.Core.Tests.Fixtures;

namespace OpenDisplay.Core.Tests;

/// <summary>The real EDID of an ASUS VG27AQE5A (2560 × 1440, 144 Hz), read on a Mac.</summary>
internal static class Fixtures
{
    /// <summary>Reference values are given to 4 decimals, so they match to within 0.0001.</summary>
    public const double Close = 1e-4;

    public const string AsusEdidHex =
        "00ffffffffffff0006b320aa0101010121230103803c22782a7435ae5046a4250a5054254a008140818081c0a940d1c0010101010101565e00a0a0a029503020350055502100001a000000fd0030901ee63c000a202020202020000000fc005647323741514535410a202020000000ff0057314c4d54463137353133300a0179";

    public static byte[] AsusEdid => Convert.FromHexString(AsusEdidHex);
}

public class EdidTests
{
    [Fact]
    public void ReadsTheMonitorsIdentityAndColours()
    {
        var e = Edid.Parse(Fixtures.AsusEdid)!;
        Assert.Equal("AUS", e.Manufacturer);
        Assert.Equal(0xAA20, e.ProductCode);
        Assert.Equal("VG27AQE5A", e.Name);
        Assert.Equal((2560, 1440), (e.NativeWidth, e.NativeHeight));
        Assert.Equal(0.6807, e.Red.X, Close);
        Assert.Equal(0.3154, e.Red.Y, Close);
        Assert.Equal(0.6406, e.Green.Y, Close);
        Assert.Equal(0.3135, e.White.X, Close);
        Assert.Equal(2.2, e.Gamma, 3);
        Assert.True(e.IsWiderThanSrgb);
    }

    [Fact]
    public void RejectsDataThatIsNotAnEdid()
    {
        Assert.Null(Edid.Parse(new byte[128]));
        Assert.Null(Edid.Parse(Fixtures.AsusEdid.AsSpan(0, 64)));
        var corrupt = Fixtures.AsusEdid;
        corrupt[30] ^= 0x01;
        Assert.Null(Edid.Parse(corrupt));   // checksum no longer adds up
    }
}

public class DisplayProfileTests
{
    private static (double x, double y) Xy(double[] v) => (v[0] / v.Sum(), v[1] / v.Sum());

    [Fact]
    public void MatchesTheProfileMacOSBuiltForTheSameMonitor()
    {
        // macOS's VG27AQE5A profile stores these D50-adapted primaries.
        var c = DisplayProfile.Compute(Edid.Parse(Fixtures.AsusEdid)!);
        var (rx, ry) = Xy(c.Red);
        var (gx, gy) = Xy(c.Green);
        var (bx, by) = Xy(c.Blue);
        Assert.Equal(0.6832, rx, Close);
        Assert.Equal(0.3154, ry, Close);
        Assert.Equal(0.2940, gx, Close);
        Assert.Equal(0.6355, gy, Close);
        Assert.Equal(0.1478, bx, Close);
        Assert.Equal(0.0424, by, Close);
        var (wx, wy) = Xy(c.WhitePoint);
        Assert.Equal(0.3135, wx, Close);
        Assert.Equal(0.3291, wy, Close);
    }

    [Fact]
    public void ColorantsAddUpToD50()
    {
        var c = DisplayProfile.Compute(Edid.Parse(Fixtures.AsusEdid)!);
        for (int i = 0; i < 3; i++)
            Assert.Equal(DisplayProfile.D50[i], c.Red[i] + c.Green[i] + c.Blue[i], 1e-9);
    }

    [Fact]
    public void WritesAWellFormedIccProfile()
    {
        var edid = Edid.Parse(Fixtures.AsusEdid)!;
        var bytes = DisplayProfile.Build(edid, "VG27AQE5A", new DateTime(2026, 12, 1));
        Assert.Equal(bytes.Length, (bytes[0] << 24) | (bytes[1] << 16) | (bytes[2] << 8) | bytes[3]);
        Assert.Equal(0, bytes.Length % 4);
        Assert.Equal("mntr", System.Text.Encoding.ASCII.GetString(bytes, 12, 4));
        Assert.Equal("acsp", System.Text.Encoding.ASCII.GetString(bytes, 36, 4));

        var computed = DisplayProfile.Compute(edid);
        var red = DisplayProfile.ReadXyz(bytes, "rXYZ")!;
        // Stored as s15Fixed16, so within half a step of 1/65536.
        for (int i = 0; i < 3; i++) Assert.Equal(computed.Red[i], red[i], 1.0 / 65536);
        Assert.NotNull(DisplayProfile.ReadXyz(bytes, "wtpt"));
        Assert.Equal(2.2, DisplayProfile.ReadGamma(bytes, "gTRC")!.Value, 1.0 / 256);   // u8Fixed8
        Assert.Null(DisplayProfile.ReadXyz(bytes, "none"));
    }
}

public class ModeModelTests
{
    private static ModeModel Asus() => new(new[]
    {
        new DisplayMode(2560, 1440, 144), new DisplayMode(2560, 1440, 120), new DisplayMode(2560, 1440, 60),
        new DisplayMode(1920, 1080, 144), new DisplayMode(1920, 1080, 100), new DisplayMode(1920, 1080, 60),
        new DisplayMode(1600, 1200, 60), new DisplayMode(1280, 720, 60), new DisplayMode(1280, 720, 60),
    }, new Resolution(2560, 1440));

    [Fact]
    public void ResolutionsAreNativeFirstAndSameShape()
    {
        Assert.Equal(new[] { new Resolution(2560, 1440), new Resolution(1920, 1080), new Resolution(1280, 720) }, Asus().Resolutions());
    }

    [Fact]
    public void CurrentResolutionIsAlwaysListed() =>
        Assert.Contains(new Resolution(1600, 1200), Asus().Resolutions(new Resolution(1600, 1200)));

    [Fact]
    public void RatesAreHighestFirst() => Assert.Equal(new[] { 144, 100, 60 }, Asus().Rates(new Resolution(1920, 1080)));

    [Fact]
    public void DynamicComesFirstInTheRefreshList()
    {
        Assert.Equal(new[] { "Dynamic (up to 144 Hz)", "144 Hz", "120 Hz", "60 Hz" },
                     ModeModel.RefreshChoices(new[] { 60, 120, 144 }, dynamicUpTo: 144).Select(c => c.ToString()));
        Assert.Equal(new[] { "120 Hz", "60 Hz" }, ModeModel.RefreshChoices(new[] { 60, 120 }, null).Select(c => c.ToString()));
    }

    [Fact]
    public void NativeFallsBackToTheLargestMode() =>
        Assert.Equal(new Resolution(2560, 1440), new ModeModel(Asus().Modes).Native);

    [Fact]
    public void ScaleLooksLikeTheSameSizeAsTheMac() =>
        Assert.Equal(new Resolution(2048, 1152), ModeModel.LooksLike(new Resolution(2560, 1440), 125));

    [Fact]
    public void AllowedScalesComeFromWindowsRecommendation()
    {
        Assert.Equal(new[] { 100, 125, 150, 175 }, ModeModel.AllowedScales(recommended: 100, stepsDown: 0, stepsUp: 3));
        Assert.Equal(new[] { 100, 125, 150 }, ModeModel.AllowedScales(recommended: 125, stepsDown: 1, stepsUp: 1));
        Assert.Equal(new[] { 100 }, ModeModel.AllowedScales(recommended: 110, stepsDown: 0, stepsUp: 2));
    }

    [Fact]
    public void SizeGoesFromLargerTextToMoreSpace() =>
        Assert.Equal(new[] { 175, 150, 125, 100 }, ModeModel.SizeStops(new[] { 100, 125, 150, 175 }));

    [Fact]
    public void KeepRateAndClosestScale()
    {
        Assert.Equal(120, ModeModel.KeepRate(new[] { 60, 120, 144 }, 120));
        Assert.Equal(144, ModeModel.KeepRate(new[] { 60, 144 }, 100));
        Assert.Equal(125, ModeModel.ClosestScale(new[] { 100, 125, 150 }, 130));
    }
}

public class SettingsTests
{
    [Fact]
    public void RoundTripsAndUsesDefaultsForMissingKeys()
    {
        var dir = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString());
        var path = Path.Combine(dir, "settings.json");
        var s = new AppSettings { AutoOffBuiltIn = false };
        s.Edit("A").Mode = new SavedMode(2560, 1440, 144, 125);
        s.Edit("A").AccurateColor = false;
        s.Save(path);
        var back = AppSettings.Load(path);
        Assert.False(back.AutoOffBuiltIn);
        Assert.Equal(new SavedMode(2560, 1440, 144, 125), back.Prefs("A").Mode);
        Assert.False(back.Prefs("A").AccurateColor);
        Assert.True(back.Prefs("B").AccurateColor);

        File.WriteAllText(path, """{"displays":{"A":{}}}""");
        var partial = AppSettings.Load(path);
        Assert.True(partial.AutoOffBuiltIn);
        Assert.True(partial.Prefs("A").AccurateColor);
    }

    [Fact]
    public void UnreadableFileGivesDefaults()
    {
        var path = Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".json");
        File.WriteAllText(path, "not json");
        Assert.True(AppSettings.Load(path).RestoreOnReconnect);
    }

    [Fact]
    public void BrightnessByTimeOfDayIsOffUnlessTurnedOn()
    {
        var path = Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".json");
        File.WriteAllText(path, "{\"restoreOnReconnect\": true}");
        Assert.False(AppSettings.Load(path).AutoBrightness);
        new AppSettings { AutoBrightness = true }.Save(path);
        Assert.True(AppSettings.Load(path).AutoBrightness);
    }
}

public class BuiltInRuleTests
{
    [Theory]
    //          switch monitor builtInOn byUs   lid
    [InlineData(true,  true,  true,  false, false, BuiltInAction.TurnOff)]   // monitor connects
    [InlineData(true,  true,  false, true,  false, BuiltInAction.None)]      // already off with a monitor
    [InlineData(true,  false, false, true,  false, BuiltInAction.TurnOn)]    // monitor unplugged
    [InlineData(false, true,  false, true,  false, BuiltInAction.TurnOn)]    // switch turned off
    [InlineData(false, true,  true,  false, false, BuiltInAction.None)]      // switch off, display on
    [InlineData(true,  false, true,  false, false, BuiltInAction.None)]      // never the only screen
    [InlineData(true,  false, false, false, false, BuiltInAction.TurnOn)]    // last monitor unplugged, someone else turned it off
    [InlineData(false, false, false, false, false, BuiltInAction.TurnOn)]    // no monitor, switch off: still never without a screen
    [InlineData(false, true,  false, false, false, BuiltInAction.None)]      // someone else turned it off, monitor still there
    [InlineData(true,  false, false, true,  true,  BuiltInAction.None)]      // lid closed
    [InlineData(false, true,  false, true,  true,  BuiltInAction.None)]      // lid closed, switch off
    public void Decides(bool autoOff, bool hasMonitor, bool on, bool byUs, bool lid, BuiltInAction expected) =>
        Assert.Equal(expected, BuiltInRule.Decide(autoOff, hasMonitor, on, byUs, lid));
}

/// <summary>The same cases as the macOS DaylightTests. Every time is given in a named zone, so the machine's own zone doesn't matter.</summary>
public class DaylightTests
{
    private static TimeZoneInfo Zone(string id) => TimeZoneInfo.FindSystemTimeZoneById(id);

    private static DateTimeOffset Date(string s, string zone)
    {
        var local = DateTime.ParseExact(s, "yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);
        return new DateTimeOffset(local, Zone(zone).GetUtcOffset(local));
    }

    private static double Seconds(DateTimeOffset t) => t.ToUnixTimeMilliseconds() / 1000.0;

    /// <summary>Within a few minutes of published times: the place is the time zone's main city.</summary>
    private static void AssertSun(string zone, Coordinates place, string day, string sunrise, string sunset)
    {
        var sun = Daylight.SunTimes(Date($"{day} 12:00", zone), place, Zone(zone));
        Assert.NotNull(sun);
        var s = sun.GetValueOrDefault();
        Assert.Equal(Seconds(Date($"{day} {sunrise}", zone)), Seconds(s.Sunrise), 180.0);
        Assert.Equal(Seconds(Date($"{day} {sunset}", zone)), Seconds(s.Sunset), 180.0);
    }

    [Fact]
    public void PeriodIdsNameEachPeriodOnce()
    {
        const string zone = "Asia/Jerusalem";
        var place = new Coordinates(31.781, 35.224);
        string Id(string when)
        {
            var d = Date(when, zone);
            return BrightnessSuggestion.At(d, Daylight.SunTimes(d, place, Zone(zone)), Zone(zone)).PeriodId(d, Zone(zone));
        }
        Assert.Equal("2026-12-01 day", Id("2026-12-01 09:00"));
        Assert.Equal("2026-12-01 evening", Id("2026-12-01 18:00"));
        Assert.Equal("2026-12-01 night", Id("2026-12-01 23:00"));
        Assert.Equal("2026-12-01 night", Id("2026-12-02 03:00"));   // a night keeps the date it began
        Assert.Equal("2026-12-02 day", Id("2026-12-02 09:00"));
    }

    [Fact]
    public void SuggestionOncePerDisplayPerPeriod()
    {
        var s = new AppSettings();
        Assert.True(s.TakeSuggestion("2026-12-04 day", "A"));      // first time in a period
        Assert.False(s.TakeSuggestion("2026-12-04 day", "A"));     // then the person's level stands
        Assert.True(s.TakeSuggestion("2026-12-04 day", "B"));      // another display still gets it
        Assert.True(s.TakeSuggestion("2026-12-04 evening", "A"));  // a new period starts over
        Assert.Equal(new[] { "A" }, s.SuggestedDisplays);
    }

    /// <summary>Expected times are NOAA's (its solar calculator), which matches published tables.</summary>
    [Fact]
    public void SunTimesMatchPublishedTables()
    {
        AssertSun("Europe/London", new Coordinates(51.508, -0.125), "2024-06-21", "04:43", "21:21");
        AssertSun("America/New_York", new Coordinates(40.714, -74.006), "2024-03-20", "06:58", "19:09");
        AssertSun("Asia/Jerusalem", new Coordinates(31.781, 35.224), "2026-12-01", "06:21", "16:35");
        AssertSun("Australia/Sydney", new Coordinates(-33.867, 151.217), "2024-12-21", "05:41", "20:05");
    }

    [Fact]
    public void NoSunriseOrSunset()
    {
        var svalbard = new Coordinates(78.22, 15.65);
        var zone = Zone("Arctic/Longyearbyen");
        Assert.Null(Daylight.SunTimes(Date("2024-12-21 12:00", "Arctic/Longyearbyen"), svalbard, zone));   // polar night
        Assert.Null(Daylight.SunTimes(Date("2024-06-21 12:00", "Arctic/Longyearbyen"), svalbard, zone));   // midnight sun
    }

    [Fact]
    public void ReadsTheZoneTable()
    {
        const string tab = "# comment\n" +
                           "GB\t+513030-0000731\tEurope/London\n" +
                           "IL\t+314650+0351326\tAsia/Jerusalem\n" +
                           "US\t+404251-0740023\tAmerica/New_York\tEastern (most areas)\n" +
                           "AU\t-3352+15113\tAustralia/Sydney\tNew South Wales (most areas)";
        var jerusalem = Daylight.Coordinates("Asia/Jerusalem", tab)!.Value;
        Assert.Equal(31 + 46.0 / 60 + 50.0 / 3600, jerusalem.Latitude, 1e-9);
        Assert.Equal(35 + 13.0 / 60 + 26.0 / 3600, jerusalem.Longitude, 1e-9);
        var london = Daylight.Coordinates("Europe/London", tab)!.Value;
        Assert.Equal(-(7.0 / 60 + 31.0 / 3600), london.Longitude, 1e-9);
        var sydney = Daylight.Coordinates("Australia/Sydney", tab)!.Value;
        Assert.Equal(-(33 + 52.0 / 60), sydney.Latitude, 1e-9);
        Assert.Equal(151 + 13.0 / 60, sydney.Longitude, 1e-9);
        Assert.Null(Daylight.Coordinates("US/Pacific", tab));
        Assert.Null(Daylight.ParseIso6709("+31+035"));
    }

    [Fact]
    public void BuiltInZoneTabKnowsTheZones()
    {
        var jerusalem = Daylight.Coordinates("Asia/Jerusalem", Daylight.ZoneTab)!.Value;
        Assert.Equal(31 + 46.0 / 60 + 50.0 / 3600, jerusalem.Latitude, 1e-9);
        Assert.Equal<Coordinates?>(jerusalem, Daylight.CoordinatesOf(Zone("Asia/Jerusalem")));
        Assert.NotNull(Daylight.Coordinates("Asia/Kolkata", Daylight.ZoneTab));
    }

    [Fact]
    public void SuggestionFollowsTheSun()
    {
        const string zone = "Asia/Jerusalem";
        var sun = new SunTimes(Date("2026-12-01 06:16", zone), Date("2026-12-01 16:37", zone));
        DayPeriod Period(string time) => BrightnessSuggestion.At(Date($"2026-12-01 {time}", zone), sun, Zone(zone)).Period;
        Assert.Equal(DayPeriod.Night, Period("05:00"));
        Assert.Equal(DayPeriod.Day, Period("06:16"));
        Assert.Equal(DayPeriod.Day, Period("16:36"));
        Assert.Equal(DayPeriod.Evening, Period("16:37"));
        Assert.Equal(DayPeriod.Evening, Period("21:59"));
        Assert.Equal(DayPeriod.Night, Period("22:00"));
        Assert.Equal(DayPeriod.Night, Period("23:30"));
        Assert.Equal(0.8, new BrightnessSuggestion(DayPeriod.Day).Level);
        Assert.Equal(0.5, new BrightnessSuggestion(DayPeriod.Evening).Level);
        Assert.Equal(0.3, new BrightnessSuggestion(DayPeriod.Night).Level);
    }

    [Fact]
    public void LateSunsetKeepsAnHourOfEvening()
    {
        const string zone = "Europe/Oslo";
        var sun = new SunTimes(Date("2024-06-21 03:54", zone), Date("2024-06-21 22:44", zone));
        DayPeriod Period(string time) => BrightnessSuggestion.At(Date($"2024-06-21 {time}", zone), sun, Zone(zone)).Period;
        Assert.Equal(DayPeriod.Day, Period("22:30"));
        Assert.Equal(DayPeriod.Evening, Period("23:30"));
        Assert.Equal(DayPeriod.Night, Period("23:50"));
    }

    [Fact]
    public void ClockWithoutSunTimes()
    {
        const string zone = "UTC";
        DayPeriod Period(string time) => BrightnessSuggestion.At(Date($"2024-01-10 {time}", zone), null, Zone(zone)).Period;
        Assert.Equal(DayPeriod.Night, Period("06:59"));
        Assert.Equal(DayPeriod.Day, Period("07:00"));
        Assert.Equal(DayPeriod.Evening, Period("17:00"));
        Assert.Equal(DayPeriod.Night, Period("22:00"));
    }
}

public sealed class FoldersTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString());
    private string Old => Path.Combine(_root, "Open Display");
    private string New => Path.Combine(_root, "Display");

    public FoldersTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); } catch (IOException) { }
    }

    private static void Write(string text, string folder, string name)
    {
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, name), text);
    }

    private static string? Read(string folder, string name)
    {
        var path = Path.Combine(folder, name);
        return File.Exists(path) ? File.ReadAllText(path) : null;
    }

    [Fact]
    public void MovesTheOldFolder()
    {
        Write("saved", Old, "settings.json");
        Write("icc", Path.Combine(Old, "Profiles"), "VG27AQE5A (Open Display).icc");
        Assert.Equal(New, Folders.Use(New, movingFrom: Old));
        Assert.Equal("saved", Read(New, "settings.json"));
        Assert.Equal("icc", Read(Path.Combine(New, "Profiles"), "VG27AQE5A (Open Display).icc"));
        Assert.False(Directory.Exists(Old));
    }

    [Fact]
    public void NothingToMove()
    {
        Assert.Equal(New, Folders.Use(New, movingFrom: Old));
        Assert.False(Directory.Exists(New));
    }

    [Fact]
    public void TheNewFolderKeepsItsFilesAndGetsTheRest()
    {
        Write("old", Old, "settings.json");
        Write("log", Old, "log.txt");
        Write("new", New, "settings.json");
        Assert.Equal(New, Folders.Use(New, movingFrom: Old));
        Assert.Equal("new", Read(New, "settings.json"));
        Assert.Equal("log", Read(New, "log.txt"));
        Assert.Equal("old", Read(Old, "settings.json"));
    }

    [Fact]
    public void AnEmptiedOldFolderIsRemoved()
    {
        Write("log", Old, "log.txt");
        Write("new", New, "settings.json");
        Folders.Use(New, movingFrom: Old);
        Assert.Equal("log", Read(New, "log.txt"));
        Assert.False(Directory.Exists(Old));
    }
}
