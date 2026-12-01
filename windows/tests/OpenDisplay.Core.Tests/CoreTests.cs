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
    public void RatesAreLowestFirst() => Assert.Equal(new[] { 60, 100, 144 }, Asus().Rates(new Resolution(1920, 1080)));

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
}

public class BuiltInRuleTests
{
    [Theory]
    [InlineData(true, false, true, true, false, false, BuiltInAction.TurnOff)]   // monitor connects
    [InlineData(false, false, true, true, false, false, BuiltInAction.None)]     // rule off
    [InlineData(true, true, true, true, false, false, BuiltInAction.None)]       // turned back on by hand
    [InlineData(true, false, false, false, true, false, BuiltInAction.TurnOn)]   // monitor unplugged
    [InlineData(false, false, false, false, true, false, BuiltInAction.TurnOn)]  // rule turned off meanwhile
    [InlineData(true, false, false, false, false, false, BuiltInAction.None)]    // someone else turned it off
    [InlineData(true, false, false, false, true, true, BuiltInAction.None)]      // lid closed
    public void Decides(bool autoOff, bool overridden, bool hasMonitor, bool on, bool byUs, bool lid, BuiltInAction expected) =>
        Assert.Equal(expected, BuiltInRule.Decide(autoOff, overridden, hasMonitor, on, byUs, lid));
}
