using FFmpeg.AutoGen;

namespace Kiyas.Core;

/// <summary>
/// Bir karenin renk dağılımı: histogram, dalga biçimi ve vektörskop. Değerler dosyadaki kod değerleridir
/// (gösterim ayarları ve ton eşleme katılmaz); sınırlı ve tam aralık aynı 0–100 ölçeğine getirilir.
/// </summary>
public sealed class ScopeData
{
    public const int Bins = 128, WaveWidth = 240, WaveHeight = 128, VectorSize = 128;
    /// <summary>Dalga ve histogram eksenini, taşan değerler görünsün diye −%5 ile %105 arasında çizeriz.</summary>
    public const double Low = -0.05, High = 1.05;

    /// <summary>Y, R, G, B; her biri toplamı 1 olan oranlar.</summary>
    public float[][] Histograms { get; } = [new float[Bins], new float[Bins], new float[Bins], new float[Bins]];
    /// <summary>Satır 0 en parlak; sütunun en yoğun hücresi 1 olacak biçimde.</summary>
    public float[] Wave { get; } = new float[WaveWidth * WaveHeight];
    /// <summary>Yatay Cb (sol −, sağ +), dikey Cr (yukarı +).</summary>
    public float[] Vector { get; } = new float[VectorSize * VectorSize];
    public double BlackShare { get; private set; }
    public double WhiteShare { get; private set; }

    public static unsafe ScopeData Of(VideoFrame frame, ColorInfo color)
    {
        var result = new ScopeData();
        var scale = Math.Min(1, 480.0 / Math.Max(frame.Width, frame.Height));
        int w = Math.Max(2, (int)(frame.Width * scale)), h = Math.Max(2, (int)(frame.Height * scale));
        // En yakın komşu: ortalama almak uç değerleri siler.
        var small = FrameTools.Convert(frame.Ptr, AVPixelFormat.AV_PIX_FMT_YUV444P, w, h, SwsFlags.SWS_POINT);
        try
        {
            var full = small->color_range == AVColorRange.AVCOL_RANGE_JPEG;
            var rgbSource = FrameTools.IsRgb(frame.Format);
            var matrix = rgbSource ? new ColorInfo(0.2126, 0.0722, false, false, 0, false, 0) : color;
            var (y0, ys, c0, cs) = full ? (0.0, 1 / 255.0, 128.0, 1 / 255.0) : (16.0, 1 / 219.0, 128.0, 1 / 224.0);
            var counts = new int[4][];
            for (var i = 0; i < 4; i++) counts[i] = new int[256];
            int black = 0, white = 0;
            for (var y = 0; y < h; y++)
            {
                byte* py = small->data[0] + y * small->linesize[0], pu = small->data[1] + y * small->linesize[1], pv = small->data[2] + y * small->linesize[2];
                for (var x = 0; x < w; x++)
                {
                    double luma = (py[x] - y0) * ys, cb = (pu[x] - c0) * cs, cr = (pv[x] - c0) * cs;
                    counts[0][py[x]]++;
                    if (luma <= 0.002) black++;
                    if (luma >= 0.998) white++;
                    var (r, g, b) = matrix.ToRgb(luma, cb, cr);
                    counts[1][Byte(r)]++;
                    counts[2][Byte(g)]++;
                    counts[3][Byte(b)]++;
                    var row = (int)((High - luma) / (High - Low) * WaveHeight);
                    if ((uint)row < WaveHeight) result.Wave[row * WaveWidth + x * WaveWidth / w]++;
                    int vx = (int)((cb + 0.5) * VectorSize), vy = (int)((0.5 - cr) * VectorSize);
                    if ((uint)vx < VectorSize && (uint)vy < VectorSize) result.Vector[vy * VectorSize + vx]++;
                }
            }

            var total = (double)w * h;
            Spread(counts[0], result.Histograms[0], v => (v - y0) * ys, total);
            for (var i = 1; i < 4; i++) Spread(counts[i], result.Histograms[i], v => v / 255.0, total);
            result.BlackShare = black / total;
            result.WhiteShare = white / total;
            Normalize(result.Wave);
            Normalize(result.Vector);
            return result;
        }
        finally
        {
            ffmpeg.av_frame_free(&small);
        }
    }

    private static int Byte(double v) => (int)Math.Round(Math.Clamp(v, 0, 1) * 255);

    /// <summary>Kod değerini kapladığı genişliğe yayar; yoksa sınırlı aralık histogramda tarak dişi gibi boşluk bırakır.</summary>
    private static void Spread(int[] counts, float[] bins, Func<double, double> level, double total)
    {
        for (var v = 0; v < 256; v++)
        {
            if (counts[v] == 0) continue;
            double from = (level(v - 0.5) - Low) / (High - Low) * Bins, to = (level(v + 0.5) - Low) / (High - Low) * Bins;
            from = Math.Clamp(from, 0, Bins - 1e-6);
            to = Math.Clamp(to, from + 1e-6, Bins);
            for (var bin = (int)from; bin < Bins && bin < to; bin++)
                bins[bin] += (float)(counts[v] / total * (Math.Min(to, bin + 1) - Math.Max(from, bin)) / (to - from));
        }
    }

    /// <summary>Logaritmik parlaklık: seyrek değerler de görünsün.</summary>
    private static void Normalize(float[] cells)
    {
        var max = cells.Max();
        if (max <= 0) return;
        var scale = 1 / Math.Log(1 + max);
        for (var i = 0; i < cells.Length; i++) cells[i] = (float)(Math.Log(1 + cells[i]) * scale);
    }
}
