using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Threading;
using Kiyas.App.Controls;
using Kiyas.App.Services;
using Kiyas.Core;
using Orientation = Avalonia.Layout.Orientation;

namespace Kiyas.App.Views;

/// <summary>Ekrandaki karelerin histogramı, dalga biçimi ve vektörskopu. Yalnız görünürken hesaplanır.</summary>
public sealed class ScopesPanel : UserControl
{
    private static readonly string[] Channels = ["Parlaklık", "Kırmızı", "Yeşil", "Mavi"];
    private readonly MainModel _model;
    private readonly StackPanel _body = new() { Margin = new Thickness(16, 14, 16, 20), Spacing = 14 };
    private readonly HistogramView _histogram = new() { Height = 132 };
    private readonly List<(MediaItem Item, ScopeView Wave, ScopeView Vector, TextBlock Clip)> _rows = [];
    private bool _busy, _again;

    public ScopesPanel(MainModel model)
    {
        _model = model;
        Content = new ScrollViewer { Content = _body };
        model.Session.ItemsChanged += () => { Build(); Queue(); };
        model.Session.FramesChanged += Queue;
        PropertyChanged += (_, e) => { if (e.Property == IsVisibleProperty) Queue(); };
        model.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(MainModel.PanelOpen)) Queue(); };
        Build();
    }

    private void Build()
    {
        _body.Children.Clear();
        _rows.Clear();
        _histogram.Data = [];
        var items = _model.Session.Items;
        if (items.Count == 0) return;
        (_histogram.Parent as Panel)?.Children.Clear();
        var channel = Ui.Choice(130, _histogram.Channel, v => { _histogram.Channel = v; _histogram.InvalidateVisual(); }, [.. Channels.Select((c, i) => (c, i))]);
        var head = Ui.Row("Histogram", channel);
        ((TextBlock)head.Children[0]).Classes.Clear();
        ((TextBlock)head.Children[0]).Classes.Add("head");
        _body.Children.Add(Ui.Card(head, new StackPanel { Children = { _histogram } }));

        foreach (var item in items)
        {
            ScopeView wave = new(false) { Height = 120 }, vector = new(true) { Width = 120, Height = 120 };
            var clip = new TextBlock { Classes = { "dim", "small" }, TextWrapping = TextWrapping.Wrap };
            Grid.SetColumn(vector, 1);
            _rows.Add((item, wave, vector, clip));
            _body.Children.Add(Ui.Card(Ui.Lettered(item.Index, item.Letter, item.Name),
                new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = 8, Children = { wave, vector } }, clip));
        }

        _body.Children.Add(Ui.Text("Solda dalga biçimi: görüntünün soldan sağa parlaklığı. Sağda vektörskop: renklerin yönü ve doygunluğu; kesik çizgi ten rengi.", "dim", "small"));
    }

    private void Queue()
    {
        if (!IsVisible || !_model.PanelOpen || _rows.Count == 0) return;
        if (_busy) { _again = true; return; }
        _busy = true;
        Dispatcher.UIThread.Post(() => _ = Compute(), DispatcherPriority.Background);
    }

    private async Task Compute()
    {
        var rows = _rows.ToArray();
        var shown = _model.Session.Shown;
        var frames = rows.Select((_, i) => i < shown.Count ? shown[i]?.AddRef() : null).ToArray();
        try
        {
            var data = await Task.Run(() => rows.Select((r, i) =>
            {
                try { return frames[i] is { } f ? ScopeData.Of(f, r.Item.Source.Color) : null; }
                catch (MediaException) { return null; }
            }).ToArray());
            if (rows.Length == _rows.Count && rows.Zip(_rows).All(p => p.First.Item == p.Second.Item))
            {
                for (var i = 0; i < rows.Length; i++)
                {
                    rows[i].Wave.Show(data[i]);
                    rows[i].Vector.Show(data[i]);
                    rows[i].Clip.Text = data[i] is { } d ? $"Tam siyah %{Format.Number(d.BlackShare * 100, "0.0")}, tam beyaz %{Format.Number(d.WhiteShare * 100, "0.0")}" : "Bu biçim için grafik çizilemiyor";
                }

                _histogram.Data = [.. rows.Select((r, i) => (r.Item.Index, data[i])).Where(p => p.Item2 != null).Select(p => (p.Index, p.Item2!))];
                _histogram.InvalidateVisual();
            }
        }
        finally
        {
            foreach (var f in frames) f?.Release();
            _busy = false;
            if (_again) { _again = false; Queue(); }
        }
    }
}

public sealed class HistogramView : Control
{
    public List<(int Index, ScopeData Data)> Data { get; set; } = [];
    public int Channel { get; set; }

    public override void Render(DrawingContext context)
    {
        double w = Bounds.Width, h = Bounds.Height - 16;
        context.DrawRectangle(Ui.Brush("Canvas"), null, new RoundedRect(new Rect(0, 0, w, h), 4));
        double X(double level) => (level - ScopeData.Low) / (ScopeData.High - ScopeData.Low) * w;
        var line = new Pen(Ui.Brush("LineStrong"));
        for (var i = 0; i <= 4; i++)
        {
            var x = Math.Round(X(i / 4.0)) + 0.5;
            context.DrawLine(line, new Point(x, 0), new Point(x, h));
            var t = new FormattedText($"%{i * 25}", Format.Culture, FlowDirection.LeftToRight, new Typeface(FontFamily.Parse("fonts:Inter#Inter")), 11, Ui.Brush("Text3"));
            context.DrawText(t, new Point(Math.Clamp(x - t.Width / 2, 0, w - t.Width), h + 2));
        }

        // Tek bir düz renk (siyah bant gibi) bütün grafiği ezmesin: tepe, en yüksek birkaç kutu dışarıda bırakılarak seçilir.
        var top = Data.SelectMany(d => d.Data.Histograms[Channel]).OrderDescending().Skip(Data.Count * 2).FirstOrDefault(0.01f) * 1.08;
        if (top <= 0) return;
        using var clip = context.PushClip(new Rect(0, 0, w, h));
        foreach (var (index, data) in Data)
        {
            var bins = data.Histograms[Channel];
            var shape = new StreamGeometry();
            var edge = new StreamGeometry();
            using (var g = shape.Open())
            using (var e = edge.Open())
            {
                g.BeginFigure(new Point(0, h), true);
                for (var i = 0; i < bins.Length; i++)
                {
                    var p = new Point((i + 0.5) / bins.Length * w, h - Math.Sqrt(bins[i] / top) * h);
                    g.LineTo(p);
                    if (i == 0) e.BeginFigure(p, false); else e.LineTo(p);
                }

                g.LineTo(new Point(w, h));
                g.EndFigure(true);
                e.EndFigure(false);
            }

            var color = FileColors.Colors[index];
            context.DrawGeometry(new SolidColorBrush(color, Data.Count > 1 ? 0.10 : 0.25), null, shape);
            context.DrawGeometry(null, new Pen(new SolidColorBrush(color), 1.4), edge);
        }
    }
}

/// <summary>Dalga biçimi ya da vektörskop: yoğunluk tablosu bir resme çevrilip kılavuz çizgileriyle gösterilir.</summary>
public sealed class ScopeView(bool vector) : Control
{
    private WriteableBitmap? _bitmap;

    public void Show(ScopeData? data)
    {
        _bitmap?.Dispose();
        _bitmap = data == null ? null : Paint(data);
        InvalidateVisual();
    }

    private unsafe WriteableBitmap Paint(ScopeData data)
    {
        int w = vector ? ScopeData.VectorSize : ScopeData.WaveWidth, h = vector ? ScopeData.VectorSize : ScopeData.WaveHeight;
        var cells = vector ? data.Vector : data.Wave;
        var bitmap = new WriteableBitmap(new PixelSize(w, h), new Vector(96, 96), PixelFormat.Rgba8888, AlphaFormat.Premul);
        using var locked = bitmap.Lock();
        for (var y = 0; y < h; y++)
        {
            var row = (byte*)locked.Address + y * locked.RowBytes;
            for (var x = 0; x < w; x++)
            {
                double v = Math.Min(1, cells[y * w + x] * 1.25), r = 0.80, g = 0.92, b = 0.86;
                if (vector)
                {
                    // Her nokta gösterdiği rengin kendisiyle boyanır.
                    double cb = ((x + 0.5) / w - 0.5) * 1.4, cr = (0.5 - (y + 0.5) / h) * 1.4;
                    r = Math.Clamp(0.66 + 1.5748 * cr, 0.15, 1);
                    g = Math.Clamp(0.66 - 0.1873 * cb - 0.4681 * cr, 0.15, 1);
                    b = Math.Clamp(0.66 + 1.8556 * cb, 0.15, 1);
                }

                row[x * 4] = (byte)(r * v * 255);
                row[x * 4 + 1] = (byte)(g * v * 255);
                row[x * 4 + 2] = (byte)(b * v * 255);
                row[x * 4 + 3] = (byte)(v * 255);
            }
        }

        return bitmap;
    }

    // BT.709 %75 renk çubuklarının Cb, Cr yerleri: kırmızı, sarı, yeşil, camgöbeği, mavi, eflatun.
    private static readonly (double Cb, double Cr)[] Targets =
        [.. new (double R, double G, double B)[] { (1, 0, 0), (1, 1, 0), (0, 1, 0), (0, 1, 1), (0, 0, 1), (1, 0, 1) }.Select(t =>
        {
            var y = 0.2126 * t.R + 0.7152 * t.G + 0.0722 * t.B;
            return (0.75 * (t.B - y) / 1.8556, 0.75 * (t.R - y) / 1.5748);
        })];

    public override void Render(DrawingContext context)
    {
        double w = Bounds.Width, h = Bounds.Height;
        var area = new Rect(0, 0, w, h);
        context.DrawRectangle(Ui.Brush("Canvas"), null, new RoundedRect(area, 4));
        var guide = new Pen(Ui.Brush("LineStrong"));
        var font = new Typeface(FontFamily.Parse("fonts:Inter#Inter"));
        if (vector)
        {
            context.DrawEllipse(null, guide, area.Center, w * 0.48, h * 0.48);
            context.DrawLine(guide, new Point(w / 2, 0), new Point(w / 2, h));
            context.DrawLine(guide, new Point(0, h / 2), new Point(w, h / 2));
            var skin = 123 * Math.PI / 180;
            context.DrawLine(new Pen(Ui.Brush("Text3"), 1, new DashStyle([2, 3], 0)), area.Center, area.Center + new Vector(Math.Cos(skin), -Math.Sin(skin)) * (w * 0.48));
            foreach (var (cb, cr) in Targets)
                context.DrawRectangle(null, new Pen(Ui.Brush("Text3")), new Rect((cb + 0.5) * w - 3, (0.5 - cr) * h - 3, 6, 6));
        }
        else
        {
            for (var i = 0; i <= 4; i++)
            {
                var y = Math.Round((ScopeData.High - i / 4.0) / (ScopeData.High - ScopeData.Low) * h) + 0.5;
                context.DrawLine(guide, new Point(0, y), new Point(w, y));
            }
        }

        if (_bitmap != null)
            using (context.PushRenderOptions(new RenderOptions { BitmapInterpolationMode = BitmapInterpolationMode.HighQuality }))
                context.DrawImage(_bitmap, area);
        if (vector) return;
        foreach (var level in (double[])[1, 0.5, 0])
        {
            var t = new FormattedText($"{level * 100:0}", Format.Culture, FlowDirection.LeftToRight, font, 10, Ui.Brush("Text3"));
            var y = (ScopeData.High - level) / (ScopeData.High - ScopeData.Low) * h;
            context.DrawText(t, new Point(3, level > 0.9 ? y + 1 : y - t.Height - 1));
        }
    }
}
