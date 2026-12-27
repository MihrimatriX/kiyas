namespace Kiyas.Core;

/// <summary>Tek pikselin dosyadaki ham değerleri ve 8 bit RGB karşılığı.</summary>
public readonly record struct PixelSample(int R, int G, int B, int Y, int Cb, int Cr, bool IsRgb, int Depth);

public static unsafe class PixelProbe
{
    /// <param name="x">Yönlendirme uygulanmış görüntüdeki sütun.</param>
    public static PixelSample? Read(VideoFrame frame, ColorInfo color, Orientation turn, int x, int y)
    {
        if (PixelLayout.Of(frame.Format) is not { } layout) return null;
        int w = frame.Width, h = frame.Height;
        int outW = turn.SwapsAxes ? h : w, outH = turn.SwapsAxes ? w : h;
        if (x < 0 || y < 0 || x >= outW || y >= outH) return null;
        double cx = x + 0.5 - outW / 2.0, cy = y + 0.5 - outH / 2.0;
        int px = Math.Clamp((int)Math.Floor(turn.A * cx + turn.B * cy + w / 2.0), 0, w - 1);
        int py = Math.Clamp((int)Math.Floor(turn.C * cx + turn.D * cy + h / 2.0), 0, h - 1);
        var f = frame.Ptr;

        int At(uint plane, int column, int row, int step, int component)
        {
            var p = f->data[plane] + (long)row * f->linesize[plane] + (column * step + component) * layout.BytesPerSample;
            return (layout.BytesPerSample == 2 ? *(ushort*)p : *p) >> layout.Shift;
        }

        double max = (1 << layout.Depth) - 1;
        int Byte(double v) => (int)Math.Round(Math.Clamp(v, 0, 1) * 255);
        switch (layout.Kind)
        {
            case PixelKind.PackedRgba:
            {
                int r = At(0, px, py, 4, 0), g = At(0, px, py, 4, 1), b = At(0, px, py, 4, 2);
                return new PixelSample(Byte(r / max), Byte(g / max), Byte(b / max), 0, 0, 0, true, layout.Depth);
            }
            case PixelKind.PlanarGbr:
            {
                int g = At(0, px, py, 1, 0), b = At(1, px, py, 1, 0), r = At(2, px, py, 1, 0);
                return new PixelSample(Byte(r / max), Byte(g / max), Byte(b / max), 0, 0, 0, true, layout.Depth);
            }
        }

        var luma = At(0, px, py, 1, 0);
        int cb = 1 << (layout.Depth - 1), cr = cb;
        int ux = px >> layout.ChromaShiftX, uy = py >> layout.ChromaShiftY;
        if (layout.Kind == PixelKind.PlanarYuv) (cb, cr) = (At(1, ux, uy, 1, 0), At(2, ux, uy, 1, 0));
        else if (layout.Kind == PixelKind.SemiPlanarYuv) (cb, cr) = (At(1, ux, uy, 2, 0), At(1, ux, uy, 2, 1));
        var (y0, ys, c0, cs) = color.Scale(layout.Depth);
        var (rr, gg, bb) = color.ToRgb((luma - y0) * ys, (cb - c0) * cs, (cr - c0) * cs);
        return new PixelSample(Byte(rr), Byte(gg), Byte(bb), luma, cb, cr, false, layout.Depth);
    }
}
