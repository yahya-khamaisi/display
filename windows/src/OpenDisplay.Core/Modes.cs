namespace OpenDisplay.Core;

/// <summary>A width and height in pixels.</summary>
public readonly record struct Resolution(int Width, int Height) : IComparable<Resolution>
{
    public long Area => (long)Width * Height;
    public double Aspect => Height == 0 ? 0 : (double)Width / Height;
    public int CompareTo(Resolution other) => Area != other.Area ? Area.CompareTo(other.Area) : Width.CompareTo(other.Width);
    public override string ToString() => $"{Width} × {Height}";
}

/// <summary>One mode Windows offers for a display.</summary>
public readonly record struct DisplayMode(int Width, int Height, int RefreshHz)
{
    public Resolution Resolution => new(Width, Height);
}

/// <summary>
/// One entry in the Refresh rate list: a fixed rate, or Windows 11's Dynamic refresh rate, which
/// lets Windows drop to a lower rate when little moves and go up to <see cref="Hz"/> when it does.
/// The same list as on a Mac, where the variable entry is ProMotion or Variable.
/// </summary>
public readonly record struct RefreshChoice(int Hz, bool Dynamic = false)
{
    public override string ToString() => Dynamic ? $"Dynamic (up to {Hz} Hz)" : $"{Hz} Hz";
}

/// <summary>
/// Groups a display's modes the way Open Display shows them on both platforms:
/// Resolution (what the screen is sent), Size (how big things look) and Refresh rate.
/// On Windows, Size is the display scale: 2560 × 1440 at 125% looks like 2048 × 1152,
/// the same as "2048 × 1152 HiDPI" on a Mac.
/// </summary>
public sealed class ModeModel
{
    /// <summary>Windows' scale steps, in percent.</summary>
    public static readonly int[] ScaleSteps = [100, 125, 150, 175, 200, 225, 250, 300, 350, 400, 450, 500];

    public IReadOnlyList<DisplayMode> Modes { get; }
    public Resolution Native { get; }

    public ModeModel(IEnumerable<DisplayMode> modes, Resolution? native = null)
    {
        Modes = modes.Where(m => m.Width > 0 && m.Height > 0).Distinct().ToList();
        Native = native is { Width: > 0 } n ? n : Modes.Select(m => m.Resolution).DefaultIfEmpty().Max();
    }

    /// <summary>Resolutions to offer: native first, then the rest with the panel's shape, largest first.</summary>
    public IReadOnlyList<Resolution> Resolutions(Resolution? current = null)
    {
        double shape = Native.Aspect;
        var set = Modes.Select(m => m.Resolution)
            .Where(r => r == Native || Math.Abs(r.Aspect - shape) < 0.02)
            .ToHashSet();
        if (current is { } c) set.Add(c);
        return set.OrderByDescending(r => r == Native).ThenByDescending(r => r).ToList();
    }

    /// <summary>Refresh rates at a resolution, highest first.</summary>
    public IReadOnlyList<int> Rates(Resolution r) =>
        Modes.Where(m => m.Resolution == r).Select(m => m.RefreshHz).Distinct().OrderDescending().ToList();

    /// <summary>
    /// The Refresh rate list, as on a Mac: Dynamic first when the display can use it
    /// (<paramref name="dynamicUpTo"/> is the rate it goes up to), then fixed rates, highest first.
    /// </summary>
    public static IReadOnlyList<RefreshChoice> RefreshChoices(IReadOnlyList<int> rates, int? dynamicUpTo)
    {
        var list = new List<RefreshChoice>();
        if (dynamicUpTo is { } top) list.Add(new RefreshChoice(top, Dynamic: true));
        list.AddRange(rates.OrderDescending().Select(hz => new RefreshChoice(hz)));
        return list;
    }

    /// <summary>The same rate if it's still offered, otherwise the highest.</summary>
    public static int KeepRate(IReadOnlyList<int> rates, int preferred) =>
        rates.Contains(preferred) ? preferred : rates.Count > 0 ? rates.Max() : preferred;

    /// <summary>What the desktop looks like at a scale: 2560 × 1440 at 125% looks like 2048 × 1152.</summary>
    public static Resolution LooksLike(Resolution r, int scalePercent) =>
        new((int)Math.Round(r.Width * 100.0 / scalePercent), (int)Math.Round(r.Height * 100.0 / scalePercent));

    /// <summary>
    /// The scales Windows allows for a display. Windows reports them relative to its
    /// recommended scale: the recommended step and how many steps below and above it go.
    /// </summary>
    public static IReadOnlyList<int> AllowedScales(int recommended, int stepsDown, int stepsUp)
    {
        int rec = Array.IndexOf(ScaleSteps, recommended);
        if (rec < 0) return [100];
        int lo = Math.Clamp(rec - stepsDown, 0, ScaleSteps.Length - 1);
        int hi = Math.Clamp(rec + stepsUp, 0, ScaleSteps.Length - 1);
        return ScaleSteps[lo..(hi + 1)];
    }

    /// <summary>The Size slider's stops: Larger text (highest scale) to More space (100%).</summary>
    public static IReadOnlyList<int> SizeStops(IReadOnlyList<int> allowedScales) =>
        allowedScales.OrderByDescending(s => s).ToList();

    /// <summary>The allowed scale closest to a wanted one.</summary>
    public static int ClosestScale(IReadOnlyList<int> allowed, double wanted) =>
        allowed.Count == 0 ? 100 : allowed.MinBy(s => Math.Abs(s - wanted));
}
