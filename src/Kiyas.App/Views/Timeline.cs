using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Threading;
using Kiyas.App.Services;
using Kiyas.Core;

namespace Kiyas.App.Views;

public enum GraphKind { Bitrate, FrameSize, Vmaf, Psnr, Ssim }

/// <summary>Bir dosyanın zaman çizelgesindeki eğrisi (A'nın saatine çevrilmiş).</summary>
public sealed record GraphLine(int Index, double[] Times, double[] Values);

/// <summary>
/// Alttaki zaman çizelgesi: bit hızı, kare boyutu ya da kare kare ölçüm eğrileri; sürükleyerek gezinme ve döngü aralığı.
/// </summary>
public sealed class Timeline : Control
{
    private const double Left = 12, Right = 12, Top = 26, RulerHeight = 20;
    private static readonly Typeface Face = new("fonts:Inter#Inter");
    private static readonly IBrush Dim = new SolidColorBrush(Color.Parse("#A9A9B1")), Bright = new SolidColorBrush(Color.Parse("#F2F2F4"));
    private static readonly IBrush Plot = new SolidColorBrush(Color.Parse("#141416")), LoopFill = new SolidColorBrush(Color.FromArgb(0x22, 0x4C, 0xC2, 0xFF)), Shade = new SolidColorBrush(Color.FromArgb(0x90, 0x0E, 0x0E, 0x10));
    private static readonly IBrush ScaleBack = new SolidColorBrush(Color.FromArgb(0xD0, 0x14, 0x14, 0x16));
    private static readonly IPen Grid = new Pen(new SolidColorBrush(Color.Parse("#26262B"))), Cursor1 = new Pen(Brushes.White, 1.5), Hover = new Pen(new SolidColorBrush(Color.FromArgb(0x80, 255, 255, 255)));

    private MainModel? _model;
    private readonly List<(StreamGeometry Line, StreamGeometry? Area, int Index)> _paths = [];
    private List<GraphLine> _lines = [];
    private readonly List<(Rect Area, GraphKind Kind)> _tabs = [];
    private Size _built;
    private double _low, _high;
    private bool _log;
    private bool _dirty = true, _queued, _dragging, _wasPlaying;
    private double? _hover;

    public GraphKind Kind { get; private set; }
    /// <summary>Ölçüm sonuçlarını veren kaynak; ölçüm yapılmadıysa boş liste döner.</summary>
    public Func<GraphKind, List<GraphLine>> Measured { get; set; } = _ => [];

    public Timeline() => ClipToBounds = true;

    public void Attach(MainModel model)
    {
        _model = model;
        var session = model.Session;
        session.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(Session.Duration)) _dirty = true;
            InvalidateVisual();
        };
        session.ItemsChanged += () =>
        {
            foreach (var item in session.Items)
            {
                if (item.Scan is { } scan) { scan.Updated -= FromScan; scan.Updated += FromScan; }
                item.PropertyChanged -= ItemChanged;
                item.PropertyChanged += ItemChanged;
            }

            if (Kind >= GraphKind.Vmaf) Kind = GraphKind.Bitrate;
            Rebuild();
        };
    }

    private void ItemChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e) => Rebuild();

    public void Show(GraphKind kind)
    {
        Kind = kind;
        Rebuild();
    }

    public void Rebuild()
    {
        _dirty = true;
        InvalidateVisual();
    }

    // Tarama arka planda çalışır; bildirimi arayüz iş parçacığına taşı.
    private void FromScan() => Dispatcher.UIThread.Post(Queue);

    private void Queue()
    {
        if (_queued) return;
        _queued = true;
        DispatcherTimer.RunOnce(() => { _queued = false; Rebuild(); }, TimeSpan.FromMilliseconds(250));
    }

    private double Span => Math.Max(_model!.Session.Duration, 1e-3);
    private Rect PlotArea => new(Left, Top, Math.Max(1, Bounds.Width - Left - Right), Math.Max(1, Bounds.Height - Top - RulerHeight));
    private double XOf(double time) => Left + time / Span * PlotArea.Width;
    private double TimeAt(double x) => Math.Clamp((x - Left) / PlotArea.Width, 0, 1) * Span;

    private List<GraphLine> Collect()
    {
        if (Kind >= GraphKind.Vmaf) return Measured(Kind);
        var lines = new List<GraphLine>();
        foreach (var item in _model!.Session.Items)
        {
            if (item.Scan is not { } scan) continue;
            var entries = scan.Entries;
            if (entries.Length < 2) continue;
            var (times, values) = Kind == GraphKind.Bitrate ? PacketScan.Bitrate(entries) : (entries.Select(e => e.Time).ToArray(), entries.Select(e => (double)e.Size).ToArray());
            if (item.Offset != 0) times = Array.ConvertAll(times, t => t - item.Offset);
            lines.Add(new GraphLine(item.Index, times, values));
        }

        return lines;
    }

    private void Build()
    {
        _dirty = false;
        _built = Bounds.Size;
        _paths.Clear();
        _lines = Collect();
        if (_lines.Count == 0) return;
        var all = _lines.SelectMany(l => l.Values).Where(double.IsFinite).ToArray();
        if (all.Length == 0) return;
        (_low, _high) = Kind switch
        {
            GraphKind.Vmaf => (Math.Max(0, Math.Floor(Low(all) / 10) * 10), 100),
            GraphKind.Psnr => (Math.Max(0, Math.Floor(Low(all) / 5) * 5), Math.Ceiling(Math.Min(100, all.Max()) / 5) * 5),
            GraphKind.Ssim => (Math.Max(0, Math.Floor(Low(all) * 50) / 50), 1),
            // Tek bir dev kare bütün eğriyi yere yapıştırmasın: üst sınır, en büyük değerlerin biraz üstü.
            GraphKind.FrameSize => (0, Math.Max(1, Quantile(all, 0.995) * 1.1)),
            _ => (0, Math.Max(1, all.Max() * 1.08)),
        };
        if (_high <= _low) _high = _low + 1;
        // Dosyalar arasında kat kat fark varsa küçük olan yere yapışır; o zaman logaritmik ölçek.
        var tops = _lines.Select(l => l.Values.Where(double.IsFinite).DefaultIfEmpty(0).Average()).Where(v => v > 0).ToArray();
        _log = Kind <= GraphKind.FrameSize && tops.Length > 1 && tops.Max() > tops.Min() * 8;
        if (_log) _low = Math.Max(1, Math.Min(tops.Min() / 6, _high / 100));

        var area = PlotArea;
        double Part(double v) => _log ? Math.Log(v / _low) / Math.Log(_high / _low) : (v - _low) / (_high - _low);
        double Y(double v) => area.Bottom - Part(Math.Clamp(v, _low, _high)) * area.Height;
        foreach (var line in _lines)
        {
            // Sütun başına en küçük ve en büyük değer; uzun videoda hiçbir çukur kaybolmaz.
            var columns = (int)Math.Ceiling(area.Width) + 1;
            var min = new double[columns];
            var max = new double[columns];
            Array.Fill(min, double.NaN);
            for (var i = 0; i < line.Times.Length; i++)
            {
                var c = (int)((XOf(line.Times[i]) - Left) + 0.5);
                if (c < 0 || c >= columns || !double.IsFinite(line.Values[i])) continue;
                if (double.IsNaN(min[c])) min[c] = max[c] = line.Values[i];
                else { min[c] = Math.Min(min[c], line.Values[i]); max[c] = Math.Max(max[c], line.Values[i]); }
            }

            var path = new StreamGeometry();
            var fill = Kind <= GraphKind.FrameSize ? new StreamGeometry() : null;
            using (var g = path.Open())
            using (var f = fill?.Open())
            {
                var started = false;
                double lastX = 0;
                for (var c = 0; c < columns; c++)
                {
                    if (double.IsNaN(min[c])) continue;
                    var x = Left + c;
                    if (!started)
                    {
                        g.BeginFigure(new Point(x, Y(max[c])), false);
                        f?.BeginFigure(new Point(x, area.Bottom));
                        f?.LineTo(new Point(x, Y(max[c])));
                        started = true;
                    }

                    g.LineTo(new Point(x, Y(max[c])));
                    if (max[c] != min[c]) g.LineTo(new Point(x, Y(min[c])));
                    f?.LineTo(new Point(x, Y(max[c])));
                    lastX = x;
                }

                if (started)
                {
                    g.EndFigure(false);
                    f?.LineTo(new Point(lastX, area.Bottom));
                    f?.EndFigure(true);
                }
            }

            _paths.Add((path, fill, line.Index));
        }
    }

    private static double Quantile(double[] values, double q)
    {
        var sorted = (double[])values.Clone();
        Array.Sort(sorted);
        return sorted[(int)Math.Min(sorted.Length - 1, q * sorted.Length)];
    }

    private static double Low(double[] values) => values.Min();

    public override void Render(DrawingContext context)
    {
        context.FillRectangle(Brushes.Transparent, new Rect(Bounds.Size));
        if (_model == null || !_model.HasVideo || Bounds.Width < 80) return;
        if (_dirty || _built != Bounds.Size) Build();
        var session = _model.Session;
        var area = PlotArea;

        DrawTabs(context);
        context.DrawRectangle(Plot, null, new RoundedRect(area, 4));
        if (session.LoopStart != null || session.LoopEnd != null)
            context.FillRectangle(LoopFill, new Rect(new Point(XOf(session.Start), area.Top), new Point(XOf(session.End), area.Bottom)));

        for (var i = 1; i < 3; i++)
        {
            var y = area.Top + area.Height * i / 3;
            context.DrawLine(Grid, new Point(area.X, y), new Point(area.Right, y));
        }

        using (context.PushClip(new RoundedRect(area, 4)))
            foreach (var (line, fill, index) in _paths)
            {
                var color = FileColors.Colors[index];
                if (fill != null) context.DrawGeometry(new SolidColorBrush(Color.FromArgb(0x26, color.R, color.G, color.B)), null, fill);
                context.DrawGeometry(null, new Pen(FileColors.Brush(index), 1.25, lineJoin: PenLineJoin.Round), line);
            }

        if (_paths.Count > 0)
        {
            Scale(context, Value(_high) + (_log ? "  (log)" : ""), area.X + 4, area.Y + 3);
            Scale(context, _low <= 0 ? "0" : Value(_low), area.X + 4, area.Bottom - 17);
        }
        else
        {
            var scanning = session.Items.Any(i => i.Scan is { Done: false });
            Write(context, scanning ? "Kareler taranıyor…" : "Bu dosyada kare bilgisi yok", area.Center.X - 60, area.Center.Y - 8, Dim, 12);
        }

        DrawRuler(context, area);
        if (session.LoopStart != null || session.LoopEnd != null)
        {
            context.FillRectangle(Shade, new Rect(new Point(area.X, area.Top), new Point(XOf(session.Start), area.Bottom)));
            context.FillRectangle(Shade, new Rect(new Point(XOf(session.End), area.Top), new Point(area.Right, area.Bottom)));
        }

        var at = XOf(session.Position);
        context.DrawLine(Cursor1, new Point(at, area.Top - 3), new Point(at, area.Bottom + 5));
        var handle = new StreamGeometry();
        using (var g = handle.Open())
        {
            g.BeginFigure(new Point(at - 5, area.Top - 6));
            g.LineTo(new Point(at + 5, area.Top - 6));
            g.LineTo(new Point(at, area.Top + 1));
            g.EndFigure(true);
        }

        context.DrawGeometry(Brushes.White, null, handle);
        DrawValues(context, area);
    }

    private static void Scale(DrawingContext context, string text, double x, double y)
    {
        var t = Text(text, Dim, 10.5);
        context.DrawRectangle(ScaleBack, null, new RoundedRect(new Rect(x, y, t.Width + 6, 14), 3));
        context.DrawText(t, new Point(x + 3, y));
    }

    private string Value(double v) => Kind switch
    {
        GraphKind.Bitrate => Format.Rate(Math.Max(v, 0)),
        GraphKind.FrameSize => Format.Size((long)v),
        GraphKind.Psnr => v >= 100 ? "∞" : Format.Number(v, "0.0") + " dB",
        GraphKind.Ssim => Format.Number(v, "0.0000"),
        _ => Format.Number(v, "0.0"),
    };

    private void DrawTabs(DrawingContext context)
    {
        _tabs.Clear();
        double x = Left;
        foreach (var (kind, name) in (ReadOnlySpan<(GraphKind, string)>)[(GraphKind.Bitrate, "Bit hızı"), (GraphKind.FrameSize, "Kare boyutu"), (GraphKind.Vmaf, "VMAF"), (GraphKind.Psnr, "PSNR"), (GraphKind.Ssim, "SSIM")])
        {
            if (kind >= GraphKind.Vmaf && Measured(kind).Count == 0) continue;
            var on = kind == Kind;
            var text = Text(name, on ? Bright : Dim, 12, on);
            context.DrawText(text, new Point(x, 5));
            if (on) context.FillRectangle(FileColors.Brush(0), new Rect(x, 21, text.Width, 1.5));
            _tabs.Add((new Rect(x - 6, 0, text.Width + 12, 24), kind));
            x += text.Width + 18;
        }
    }

    /// <summary>İmlecin (ya da farenin) bulunduğu andaki değerler, sağ üstte.</summary>
    private void DrawValues(DrawingContext context, Rect area)
    {
        var time = _hover ?? _model!.Session.Position;
        var x = Bounds.Width - Right;
        for (var i = _lines.Count - 1; i >= 0; i--)
        {
            var line = _lines[i];
            var k = Array.BinarySearch(line.Times, time + 1e-4);
            if (k < 0) k = ~k - 1;
            if (k < 0 || k >= line.Values.Length || !double.IsFinite(line.Values[k])) continue;
            var text = Text(Value(line.Values[k]), Bright, 12);
            x -= text.Width;
            context.DrawText(text, new Point(x, 5));
            var letter = Text("ABCD"[line.Index].ToString(), FileColors.Brush(line.Index), 12, true);
            x -= letter.Width + 5;
            context.DrawText(letter, new Point(x, 5));
            x -= 14;
        }

        if (_hover is not { } hover || _dragging) return;
        var hx = XOf(hover);
        context.DrawLine(Hover, new Point(hx, area.Top), new Point(hx, area.Bottom));
        var label = Text(Format.Time(hover), Bright, 11);
        var at = Math.Clamp(hx - label.Width / 2 - 5, 0, Bounds.Width - label.Width - 10);
        context.DrawRectangle((IBrush)Application.Current!.FindResource("SurfaceHover")!, null, new RoundedRect(new Rect(at, area.Bottom + 1, label.Width + 10, 18), 4));
        context.DrawText(label, new Point(at + 5, area.Bottom + 3));
    }

    private void DrawRuler(DrawingContext context, Rect area)
    {
        double[] steps = [0.1, 0.2, 0.5, 1, 2, 5, 10, 15, 30, 60, 120, 300, 600, 900, 1800, 3600];
        var step = steps.FirstOrDefault(s => s / Span * area.Width >= 74, 7200);
        for (double t = 0; t <= Span + 1e-6; t += step)
        {
            var x = XOf(t);
            context.DrawLine(Grid, new Point(x, area.Bottom), new Point(x, area.Bottom + 4));
            var text = Text(step < 1 ? Format.Number(t, "0.0") : Format.Time(t, false), Dim, 10.5);
            if (x + 4 + text.Width < area.Right) context.DrawText(text, new Point(x + 3, area.Bottom + 4));
        }
    }

    private static FormattedText Text(string text, IBrush brush, double size, bool bold = false)
    {
        var t = new FormattedText(text, Format.Culture, FlowDirection.LeftToRight, bold ? new Typeface(Face.FontFamily, FontStyle.Normal, FontWeight.SemiBold) : Face, size, brush);
        t.SetFontFeatures([FontFeature.Parse("tnum")]);
        return t;
    }

    private static void Write(DrawingContext context, string text, double x, double y, IBrush brush, double size) => context.DrawText(Text(text, brush, size), new Point(x, y));

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        if (_model == null) return;
        var p = e.GetPosition(this);
        foreach (var (rect, kind) in _tabs)
            if (rect.Contains(p)) { Show(kind); return; }
        if (p.Y < Top - 4) return;
        _dragging = true;
        _wasPlaying = _model.Session.Playing;
        _model.Session.Playing = false;
        e.Pointer.Capture(this);
        _model.Session.Seek(TimeAt(p.X));
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        var p = e.GetPosition(this);
        _hover = p.Y >= Top - 4 && p.X >= Left - 2 && p.X <= Bounds.Width - Right + 2 ? TimeAt(p.X) : null;
        Cursor = _tabs.Any(t => t.Area.Contains(p)) ? new Cursor(StandardCursorType.Hand) : Avalonia.Input.Cursor.Default;
        if (_dragging) _model!.Session.Seek(TimeAt(p.X));
        InvalidateVisual();
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        if (!_dragging) return;
        _dragging = false;
        e.Pointer.Capture(null);
        if (_wasPlaying) _model!.Session.Playing = true;
    }

    protected override void OnPointerExited(PointerEventArgs e)
    {
        base.OnPointerExited(e);
        _hover = null;
        InvalidateVisual();
    }
}
