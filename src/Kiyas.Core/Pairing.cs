using System.Globalization;
using FFmpeg.AutoGen;

namespace Kiyas.Core;

/// <summary>Karşılaştırmanın bir tarafı.</summary>
public sealed record MediaSide(string Path, ImageShape Shape, Orientation Turn);

/// <summary>
/// İki dosyanın karelerini aynı yöne, aynı alana, aynı boyuta ve aynı renk düzenine getiren süzgeçler.
/// A'ya dokunulmaz; gerekirse yalnız ortak alana kırpılır. B, A'ya uydurulur.
/// </summary>
public sealed class Pairing
{
    private Pairing(string a, string b, int width, int height, int depth, List<string> notes)
    {
        FilterA = a;
        FilterB = b;
        Width = width;
        Height = height;
        Depth = depth;
        Notes = notes;
    }

    public string FilterA { get; }
    public string FilterB { get; }
    public int Width { get; }
    public int Height { get; }
    public int Depth { get; }
    /// <summary>Kullanıcıya söylenecek uydurma adımları.</summary>
    public List<string> Notes { get; }

    public static unsafe Pairing Of(VideoFrame a, MediaSide sideA, VideoFrame b, MediaSide sideB, FitMode fit, bool rgb, string letter = "B")
    {
        ColorInfo ca = ColorInfo.Of(a.Ptr), cb = ColorInfo.Of(b.Ptr);
        var depth = Math.Max(FrameTools.Depth(a.Format), FrameTools.Depth(b.Format));
        depth = depth <= 8 ? 8 : depth <= 10 ? 10 : 12;
        var format = rgb ? depth switch { 8 => "gbrp", 10 => "gbrp10le", _ => "gbrp12le" } : depth switch { 8 => "yuv420p", 10 => "yuv420p10le", _ => "yuv420p12le" };
        var notes = new List<string>();

        ImageShape sa = sideA.Shape, sb = sideB.Shape;
        var place = Fitting.Fit(sa, sb, fit);
        double x0 = Math.Max(0, place.X), y0 = Math.Max(0, place.Y);
        double x1 = Math.Min(sa.DisplayWidth, place.X + place.Width), y1 = Math.Min(sa.DisplayHeight, place.Y + place.Height);
        // Ortak alanın A pikseli ve B pikseli olarak yeri.
        int ax = (int)Math.Round(x0 / sa.SampleAspect), ay = (int)Math.Round(y0);
        int aw = Even((int)Math.Round(x1 / sa.SampleAspect) - ax, rgb), ah = Even((int)Math.Round(y1) - ay, rgb);
        double bx = sb.Width / place.Width, by = sb.Height / place.Height;
        int cx = (int)Math.Round((x0 - place.X) * bx), cy = (int)Math.Round((y0 - place.Y) * by);
        int cw = Math.Min(sb.Width - cx, (int)Math.Round(aw * sa.SampleAspect * bx)), ch = Math.Min(sb.Height - cy, (int)Math.Round(ah * by));
        if (aw < 8 || ah < 8 || cw < 8 || ch < 8) throw new MediaException("Ortak alan ölçülemeyecek kadar küçük");

        // Hizalama kenara yaslanıyorsa kırpma sayılmaz (tek sayılı boyutta bir piksel oynayabilir).
        var cropped = sa.Width - aw > 1 || sa.Height - ah > 1 || sb.Width - cw > 1 && Math.Abs(bx - 1) < 1e-6 || sb.Height - ch > 1 && Math.Abs(by - 1) < 1e-6;
        if (cropped) notes.Add($"En boy oranları farklı: yalnız ortak alan ölçüldü ({aw} × {ah}).");
        if (cw != aw || ch != ah) notes.Add($"{letter} farklı çözünürlükte: ölçüm için {cw} × {ch} boyutundan {aw} × {ah} boyutuna ölçeklendi (bicubic).");
        if (FrameTools.Depth(a.Format) != FrameTools.Depth(b.Format) && !rgb) notes.Add($"Bit derinlikleri farklı: ölçüm {depth} bitte yapıldı.");
        if (Math.Abs(ca.Kr - cb.Kr) > 0.01 && !ca.IsRgb && !cb.IsRgb && !rgb) notes.Add($"Renk matrisleri farklı: {letter}, A'nın matrisine çevrildi.");

        var target = ca.IsRgb ? "bt709" : Matrix(ca);
        string Chain(ColorInfo c, Orientation turn, ImageShape s, int x, int y, int w, int h)
        {
            var steps = new List<string>();
            if (Turn(turn) is { } t) steps.Add(t);
            if (x != 0 || y != 0 || w != s.Width || h != s.Height) steps.Add($"crop={w}:{h}:{x}:{y}:exact=1");
            var scale = $"scale={aw}:{ah}:flags=bicubic+accurate_rnd+full_chroma_int+full_chroma_inp:in_range={(c.FullRange ? "full" : "limited")}";
            scale += rgb ? ":out_range=full" : ":out_range=limited";
            if (!c.IsRgb) scale += $":in_color_matrix={Matrix(c)}";
            if (!rgb) scale += $":out_color_matrix={target}";
            steps.Add(scale);
            steps.Add($"format={format}");
            steps.Add("setsar=1");
            return string.Join(',', steps);
        }

        return new Pairing(Chain(ca, sideA.Turn, sa, ax, ay, aw, ah), Chain(cb, sideB.Turn, sb, cx, cy, cw, ch), aw, ah, depth, notes);
    }

    private static int Even(int value, bool keep) => keep ? value : value & ~1;

    private static string Matrix(ColorInfo c) => c.Kr switch { > 0.25 and < 0.27 => "bt2020", >= 0.29 => "bt601", _ => "bt709" };

    /// <summary>Yönü düzelten süzgeç; ekrandaki döndürmeyle aynı sonucu verir.</summary>
    public static string? Turn(Orientation o) => (o.A, o.B, o.C, o.D) switch
    {
        (1, 0, 0, 1) => null,
        (-1, 0, 0, 1) => "hflip",
        (1, 0, 0, -1) => "vflip",
        (-1, 0, 0, -1) => "hflip,vflip",
        (0, 1, 1, 0) => "transpose=0",
        (0, 1, -1, 0) => "transpose=1",
        (0, -1, 1, 0) => "transpose=2",
        (0, -1, -1, 0) => "transpose=3",
        _ => null,
    };

    internal static string F(double v) => v.ToString("0.######", CultureInfo.InvariantCulture);
}
