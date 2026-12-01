namespace OpenDisplay.Core;

/// <summary>A CIE 1931 xy chromaticity.</summary>
public readonly record struct Chromaticity(double X, double Y);

/// <summary>
/// The parts of a display's EDID (the data it reports about itself) that Open Display uses:
/// who made it, its name and native size, and its real colours (red, green, blue and white
/// primaries plus gamma). macOS builds its display profile from exactly these numbers.
/// </summary>
public sealed record Edid(
    string Manufacturer,
    ushort ProductCode,
    string? Name,
    int NativeWidth,
    int NativeHeight,
    Chromaticity Red,
    Chromaticity Green,
    Chromaticity Blue,
    Chromaticity White,
    double Gamma)
{
    /// <summary>Reads a base EDID block (128 bytes or more). Returns null if it isn't one.</summary>
    public static Edid? Parse(ReadOnlySpan<byte> e)
    {
        if (e.Length < 128) return null;
        ReadOnlySpan<byte> header = [0x00, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0x00];
        if (!e[..8].SequenceEqual(header)) return null;
        int sum = 0;
        for (int i = 0; i < 128; i++) sum += e[i];
        if ((sum & 0xFF) != 0) return null;

        int m = (e[8] << 8) | e[9];
        string manufacturer = new string(new[] { (char)(((m >> 10) & 31) + 64), (char)(((m >> 5) & 31) + 64), (char)((m & 31) + 64) });
        ushort product = (ushort)(e[10] | (e[11] << 8));
        // 0xFF means the gamma is given elsewhere; 2.2 is what displays without it assume.
        double gamma = e[23] == 0xFF ? 2.2 : (e[23] + 100) / 100.0;

        static double C(byte high, int low) => ((high << 2) | low) / 1024.0;
        byte lo1 = e[25], lo2 = e[26];
        var red = new Chromaticity(C(e[27], (lo1 >> 6) & 3), C(e[28], (lo1 >> 4) & 3));
        var green = new Chromaticity(C(e[29], (lo1 >> 2) & 3), C(e[30], lo1 & 3));
        var blue = new Chromaticity(C(e[31], (lo2 >> 6) & 3), C(e[32], (lo2 >> 4) & 3));
        var white = new Chromaticity(C(e[33], (lo2 >> 2) & 3), C(e[34], lo2 & 3));

        string? name = null;
        int width = 0, height = 0;
        for (int i = 0; i < 4; i++)
        {
            var d = e.Slice(54 + 18 * i, 18);
            if (d[0] != 0 || d[1] != 0)
            {
                // The first detailed timing is the preferred (native) mode.
                if (width == 0)
                {
                    width = d[2] | ((d[4] >> 4) << 8);
                    height = d[5] | ((d[7] >> 4) << 8);
                }
            }
            else if (d[3] == 0xFC)
            {
                var text = d[5..].ToArray();
                int end = Array.IndexOf(text, (byte)0x0A);
                name = System.Text.Encoding.ASCII.GetString(text, 0, end < 0 ? text.Length : end).Trim();
            }
        }
        return new Edid(manufacturer, product, name, width, height, red, green, blue, white, gamma);
    }

    /// <summary>True when the display covers more than sRGB, so unmanaged colours look too saturated.</summary>
    public bool IsWiderThanSrgb => Red.X > 0.65 || Green.Y > 0.62;
}
