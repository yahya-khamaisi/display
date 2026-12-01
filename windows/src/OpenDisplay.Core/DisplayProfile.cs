using System.Buffers.Binary;
using System.Text;

namespace OpenDisplay.Core;

/// <summary>
/// Builds the same display profile macOS builds from a display's EDID: an ICC v2 matrix/TRC
/// profile whose colorants are the display's own primaries, adapted to the D50 connection
/// space with the Bradford transform, and whose white point is the display's own white.
/// With it installed and Windows colour management on, Windows converts colours the way
/// macOS ColorSync does.
/// </summary>
public static class DisplayProfile
{
    public static readonly double[] D50 = [0.9642, 1.0, 0.8249];

    private static readonly double[,] Bradford =
    {
        { 0.8951, 0.2664, -0.1614 },
        { -0.7502, 1.7135, 0.0367 },
        { 0.0389, -0.0685, 1.0296 },
    };

    /// <summary>Colorants (XYZ, D50-adapted) and the media white point, as stored in the profile.</summary>
    public sealed record Colorants(double[] Red, double[] Green, double[] Blue, double[] WhitePoint);

    public static Colorants Compute(Edid edid)
    {
        static double[] Xyz(Chromaticity c) => [c.X / c.Y, 1.0, (1 - c.X - c.Y) / c.Y];
        var r = Xyz(edid.Red);
        var g = Xyz(edid.Green);
        var b = Xyz(edid.Blue);
        var w = Xyz(edid.White);

        // Scale the primaries so that full red + green + blue makes the display's white.
        var p = new double[3, 3];
        for (int i = 0; i < 3; i++) { p[i, 0] = r[i]; p[i, 1] = g[i]; p[i, 2] = b[i]; }
        var s = Mul(Inverse(p), w);
        double[] Col(double[] v, double k) => [v[0] * k, v[1] * k, v[2] * k];
        var rr = Col(r, s[0]);
        var gg = Col(g, s[1]);
        var bb = Col(b, s[2]);

        // Bradford chromatic adaptation from the display's white to D50.
        var cw = Mul(Bradford, w);
        var cd = Mul(Bradford, D50);
        var scale = new double[3, 3];
        for (int i = 0; i < 3; i++) scale[i, i] = cd[i] / cw[i];
        var adapt = MatMul(Inverse(Bradford), MatMul(scale, Bradford));
        return new Colorants(Mul(adapt, rr), Mul(adapt, gg), Mul(adapt, bb), w);
    }

    /// <summary>The profile as bytes, ready to save as an .icc file.</summary>
    public static byte[] Build(Edid edid, string description, DateTime? created = null)
    {
        var c = Compute(edid);
        var tags = new List<(string Sig, byte[] Data)>
        {
            ("desc", TextDescription(description)),
            ("cprt", Text("No copyright, use freely")),
            ("wtpt", Xyz(c.WhitePoint)),
            ("rXYZ", Xyz(c.Red)),
            ("gXYZ", Xyz(c.Green)),
            ("bXYZ", Xyz(c.Blue)),
            ("rTRC", Curve(edid.Gamma)),
            ("gTRC", Curve(edid.Gamma)),
            ("bTRC", Curve(edid.Gamma)),
        };

        int tableSize = 4 + 12 * tags.Count;
        int offset = 128 + tableSize;
        var placed = new List<(string Sig, int Offset, int Size)>();
        foreach (var (sig, data) in tags)
        {
            placed.Add((sig, offset, data.Length));
            offset += Align4(data.Length);
        }
        var bytes = new byte[offset];
        var span = bytes.AsSpan();

        // Header (ICC.1:2001-04, version 2.1).
        BinaryPrimitives.WriteUInt32BigEndian(span[0..], (uint)bytes.Length);
        BinaryPrimitives.WriteUInt32BigEndian(span[8..], 0x02100000);
        Ascii(span[12..], "mntr");
        Ascii(span[16..], "RGB ");
        Ascii(span[20..], "XYZ ");
        var t = created ?? DateTime.UtcNow;
        ushort[] date = [(ushort)t.Year, (ushort)t.Month, (ushort)t.Day, (ushort)t.Hour, (ushort)t.Minute, (ushort)t.Second];
        for (int i = 0; i < 6; i++) BinaryPrimitives.WriteUInt16BigEndian(span[(24 + 2 * i)..], date[i]);
        Ascii(span[36..], "acsp");
        Ascii(span[40..], "MSFT");
        Ascii(span[48..], "none");
        BinaryPrimitives.WriteUInt32BigEndian(span[52..], edid.ProductCode);
        WriteXyz(span[68..], D50);           // connection space illuminant
        Ascii(span[80..], "opdp");           // creator

        BinaryPrimitives.WriteUInt32BigEndian(span[128..], (uint)tags.Count);
        for (int i = 0; i < tags.Count; i++)
        {
            var entry = span[(132 + 12 * i)..];
            Ascii(entry, placed[i].Sig);
            BinaryPrimitives.WriteUInt32BigEndian(entry[4..], (uint)placed[i].Offset);
            BinaryPrimitives.WriteUInt32BigEndian(entry[8..], (uint)placed[i].Size);
            tags[i].Data.CopyTo(span[placed[i].Offset..]);
        }
        return bytes;
    }

    /// <summary>Reads a tag's XYZ value back from a profile (for checks and tests).</summary>
    public static double[]? ReadXyz(ReadOnlySpan<byte> profile, string sig)
    {
        var tag = FindTag(profile, sig);
        if (tag.IsEmpty || !tag[..4].SequenceEqual("XYZ "u8)) return null;
        return [S15(tag[8..]), S15(tag[12..]), S15(tag[16..])];
    }

    /// <summary>Reads a single-gamma curve tag back from a profile.</summary>
    public static double? ReadGamma(ReadOnlySpan<byte> profile, string sig)
    {
        var tag = FindTag(profile, sig);
        if (tag.IsEmpty || !tag[..4].SequenceEqual("curv"u8) || BinaryPrimitives.ReadUInt32BigEndian(tag[8..]) != 1) return null;
        return BinaryPrimitives.ReadUInt16BigEndian(tag[12..]) / 256.0;
    }

    private static ReadOnlySpan<byte> FindTag(ReadOnlySpan<byte> profile, string sig)
    {
        if (profile.Length < 132) return default;
        int count = (int)BinaryPrimitives.ReadUInt32BigEndian(profile[128..]);
        for (int i = 0; i < count; i++)
        {
            var entry = profile.Slice(132 + 12 * i, 12);
            if (Encoding.ASCII.GetString(entry[..4]) != sig) continue;
            int off = (int)BinaryPrimitives.ReadUInt32BigEndian(entry[4..]);
            int size = (int)BinaryPrimitives.ReadUInt32BigEndian(entry[8..]);
            return profile.Slice(off, size);
        }
        return default;
    }

    // MARK: tag encoders

    private static byte[] Xyz(double[] v)
    {
        var b = new byte[20];
        Ascii(b, "XYZ ");
        WriteXyz(b.AsSpan(8), v);
        return b;
    }

    private static byte[] Curve(double gamma)
    {
        var b = new byte[14];
        Ascii(b, "curv");
        BinaryPrimitives.WriteUInt32BigEndian(b.AsSpan(8), 1);
        BinaryPrimitives.WriteUInt16BigEndian(b.AsSpan(12), (ushort)Math.Round(gamma * 256));
        return b;
    }

    private static byte[] Text(string text)
    {
        var ascii = Encoding.ASCII.GetBytes(text);
        var b = new byte[8 + ascii.Length + 1];
        Ascii(b, "text");
        ascii.CopyTo(b, 8);
        return b;
    }

    /// <summary>ICC v2 textDescriptionType: ASCII, then empty Unicode and ScriptCode parts.</summary>
    private static byte[] TextDescription(string text)
    {
        var ascii = Encoding.ASCII.GetBytes(text);
        int n = ascii.Length + 1;
        var b = new byte[8 + 4 + n + 4 + 4 + 2 + 1 + 67];
        Ascii(b, "desc");
        BinaryPrimitives.WriteUInt32BigEndian(b.AsSpan(8), (uint)n);
        ascii.CopyTo(b, 12);
        return b;
    }

    private static void WriteXyz(Span<byte> dest, IReadOnlyList<double> v)
    {
        for (int i = 0; i < 3; i++) BinaryPrimitives.WriteInt32BigEndian(dest[(4 * i)..], (int)Math.Round(v[i] * 65536));
    }

    private static double S15(ReadOnlySpan<byte> b) => BinaryPrimitives.ReadInt32BigEndian(b) / 65536.0;

    private static void Ascii(Span<byte> dest, string s) => Encoding.ASCII.GetBytes(s, dest);

    private static int Align4(int n) => (n + 3) & ~3;

    // MARK: 3×3 maths

    private static double[] Mul(double[,] m, double[] v) =>
    [
        m[0, 0] * v[0] + m[0, 1] * v[1] + m[0, 2] * v[2],
        m[1, 0] * v[0] + m[1, 1] * v[1] + m[1, 2] * v[2],
        m[2, 0] * v[0] + m[2, 1] * v[1] + m[2, 2] * v[2],
    ];

    private static double[,] MatMul(double[,] a, double[,] b)
    {
        var r = new double[3, 3];
        for (int i = 0; i < 3; i++)
            for (int j = 0; j < 3; j++)
                r[i, j] = a[i, 0] * b[0, j] + a[i, 1] * b[1, j] + a[i, 2] * b[2, j];
        return r;
    }

    private static double[,] Inverse(double[,] m)
    {
        double a = m[0, 0], b = m[0, 1], c = m[0, 2], d = m[1, 0], e = m[1, 1], f = m[1, 2], g = m[2, 0], h = m[2, 1], i = m[2, 2];
        double det = a * (e * i - f * h) - b * (d * i - f * g) + c * (d * h - e * g);
        return new double[,]
        {
            { (e * i - f * h) / det, (c * h - b * i) / det, (b * f - c * e) / det },
            { (f * g - d * i) / det, (a * i - c * g) / det, (c * d - a * f) / det },
            { (d * h - e * g) / det, (b * g - a * h) / det, (a * e - b * d) / det },
        };
    }
}
