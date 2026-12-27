using FFmpeg.AutoGen;

namespace Kiyas.Core;

public enum FitMode { Auto, Width, Height }

/// <summary>Bir dosyanın, A'nın görüntü alanı içindeki yeri (A'nın kare piksel birimiyle).</summary>
public readonly record struct Placement(double X, double Y, double Width, double Height);

/// <summary>Yönlendirme uygulanmış piksel boyutu ve kare piksele çevrilmiş görüntü boyutu.</summary>
public readonly record struct ImageShape(int Width, int Height, double SampleAspect)
{
    public double DisplayWidth => Width * SampleAspect;
    public double DisplayHeight => Height;
    public double Aspect => DisplayWidth / DisplayHeight;
}

public static class Fitting
{
    private static readonly double[] CommonRatios = [1, 4 / 3.0, 1.5, 2, 2.25, 3, 4, 6, 0.75, 2 / 3.0, 0.5, 4 / 9.0, 1 / 3.0, 0.25];

    /// <summary>
    /// B'yi A'nın üstüne oturtur. En boy oranı aynıysa birebir örtüşür. Farklıysa çoğu zaman siyah bantlar
    /// kırpılmıştır; bu durumda ortak kenar (genişlik ya da yükseklik) bulunur ve B ortalanır.
    /// </summary>
    public static Placement Fit(ImageShape a, ImageShape b, FitMode mode = FitMode.Auto)
    {
        double byWidth = a.DisplayWidth / b.DisplayWidth, byHeight = a.DisplayHeight / b.DisplayHeight;
        if (mode == FitMode.Auto && Math.Abs(byWidth / byHeight - 1) < 0.006)
            return new Placement(0, 0, a.DisplayWidth, a.DisplayHeight);

        var scale = mode switch
        {
            FitMode.Width => byWidth,
            FitMode.Height => byHeight,
            _ => IsCommon(byWidth) ? byWidth : IsCommon(byHeight) ? byHeight : Math.Min(byWidth, byHeight),
        };
        double w = b.DisplayWidth * scale, h = b.DisplayHeight * scale;
        return new Placement((a.DisplayWidth - w) / 2, (a.DisplayHeight - h) / 2, w, h);
    }

    private static bool IsCommon(double ratio) => CommonRatios.Any(r => Math.Abs(ratio / r - 1) < 0.004);
}

/// <summary>Kareye gömülü döndürme/aynalama; çıktı pikselinden kaynak pikseline giden 2x2 matris.</summary>
public readonly record struct Orientation(int A, int B, int C, int D)
{
    public static readonly Orientation None = new(1, 0, 0, 1);
    public bool SwapsAxes => A == 0;

    /// <summary>Videoda görüntü matrisi, fotoğrafta EXIF yönü.</summary>
    public static unsafe Orientation Of(VideoFrame frame)
    {
        var side = ffmpeg.av_frame_get_side_data(frame.Ptr, AVFrameSideDataType.AV_FRAME_DATA_DISPLAYMATRIX);
        if (side != null && side->size >= 36) return Of((int*)side->data);
        return Ff.Tag(frame.Ptr->metadata, "Orientation")?.Trim() switch
        {
            "2" => new(-1, 0, 0, 1),
            "3" => new(-1, 0, 0, -1),
            "4" => new(1, 0, 0, -1),
            "5" => new(0, 1, 1, 0),
            "6" => new(0, 1, -1, 0),
            "7" => new(0, -1, -1, 0),
            "8" => new(0, -1, 1, 0),
            _ => None,
        };
    }

    public static unsafe Orientation Of(int* matrix)
    {
        // FFmpeg düzeni: x' = a*x + c*y, y' = b*x + d*y (16.16 sabit noktalı). Tersi dik matriste devriğidir.
        int S(int v) => Math.Abs(v) < 1 << 14 ? 0 : Math.Sign(v);
        var o = new Orientation(S(matrix[0]), S(matrix[1]), S(matrix[3]), S(matrix[4]));
        return Math.Abs(o.A) + Math.Abs(o.B) == 1 && Math.Abs(o.C) + Math.Abs(o.D) == 1 && Math.Abs(o.A) == Math.Abs(o.D) ? o : None;
    }
}
