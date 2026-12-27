using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Kiyas.App.Services;
using Kiyas.Core;

namespace Kiyas.App.Views;

/// <summary>Fare altındaki pikselin her dosyadaki değeri ve A'dan farkı.</summary>
public sealed class PixelReadout : Control
{
    private readonly record struct Row(int Index, PixelSample? Sample);

    private static readonly IBrush Back = new SolidColorBrush(Color.FromArgb(0xD0, 0x14, 0x14, 0x16));
    private static readonly IBrush Dim = new SolidColorBrush(Color.Parse("#A9A9B1"));
    private static readonly Typeface Face = new("fonts:Inter#Inter");
    private Row[] _rows = [];
    private (int X, int Y) _at;

    public void Update(Session session, (int X, int Y)? pixel)
    {
        if (pixel is not { } at || session.A == null)
        {
            if (_rows.Length == 0) return;
            _rows = [];
            Resize();
            return;
        }

        _at = at;
        var reference = session.A.Shape;
        var rows = new Row[session.Items.Count];
        for (var i = 0; i < rows.Length; i++)
        {
            var item = session.Items[i];
            PixelSample? sample = null;
            if (i < session.Shown.Count && session.Shown[i] is { } frame)
            {
                var place = Fitting.Fit(reference, item.Shape, item.Fit);
                double u = ((at.X + 0.5) * reference.SampleAspect - place.X) / place.Width, v = (at.Y + 0.5 - place.Y) / place.Height;
                if (u is >= 0 and < 1 && v is >= 0 and < 1)
                    sample = PixelProbe.Read(frame, item.Source.Color, item.Turn, (int)(u * item.Shape.Width), (int)(v * item.Shape.Height));
            }

            rows[i] = new Row(i, sample);
        }

        _rows = rows;
        Resize();
        InvalidateVisual();
    }

    private void Resize()
    {
        Width = _rows.Length == 0 ? 0 : 366;
        Height = _rows.Length == 0 ? 0 : 28 + _rows.Length * 19;
        IsVisible = _rows.Length > 0;
    }

    public override void Render(DrawingContext context)
    {
        if (_rows.Length == 0) return;
        context.DrawRectangle(Back, null, new RoundedRect(new Rect(Bounds.Size), 7));
        void Write(string text, double x, double y, IBrush brush, bool right = false, bool bold = false)
        {
            var t = new FormattedText(text, Format.Culture, FlowDirection.LeftToRight, bold ? new Typeface(Face.FontFamily, FontStyle.Normal, FontWeight.Bold) : Face, 12, brush);
            t.SetFontFeatures([FontFeature.Parse("tnum")]);
            context.DrawText(t, new Point(right ? x - t.Width : x, y));
        }

        Write($"x {_at.X}   y {_at.Y}", 10, 6, Dim);
        string[] heads = ["R", "G", "B", "Y", "Cb", "Cr"];
        double[] columns = [58, 94, 130, 178, 218, 258];
        for (var i = 0; i < 6; i++) if (i >= 3 || true) Write(heads[i], columns[i] + (i == 0 ? 62 : 62), 6, Dim, true);
        Write("Fark", 358, 6, Dim, true);
        var first = _rows[0].Sample;
        for (var r = 0; r < _rows.Length; r++)
        {
            var y = 25 + r * 19;
            Write("ABCD"[_rows[r].Index].ToString(), 10, y, FileColors.Brush(_rows[r].Index), bold: true);
            if (_rows[r].Sample is not { } s)
            {
                Write("görüntü dışında", 30, y, Dim);
                continue;
            }

            context.DrawRectangle(new SolidColorBrush(Color.FromRgb((byte)s.R, (byte)s.G, (byte)s.B)), new Pen(Dim, 0.5), new RoundedRect(new Rect(28, y + 1, 22, 13), 3));
            int[] rgb = [s.R, s.G, s.B], yuv = [s.Y, s.Cb, s.Cr];
            for (var i = 0; i < 3; i++) Write(rgb[i].ToString(), columns[i] + 62, y, Brushes.White, true);
            if (!s.IsRgb) for (var i = 0; i < 3; i++) Write(yuv[i].ToString(), columns[i + 3] + 62, y, Brushes.White, true);
            if (r > 0 && first is { } a)
            {
                var delta = Math.Max(Math.Abs(a.R - s.R), Math.Max(Math.Abs(a.G - s.G), Math.Abs(a.B - s.B)));
                Write(delta.ToString(), 358, y, delta > 12 ? FileColors.Brush(1) : Brushes.White, true);
            }
        }
    }
}
