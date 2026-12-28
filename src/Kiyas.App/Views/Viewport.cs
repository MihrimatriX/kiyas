using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Threading;
using Kiyas.App.Rendering;
using Kiyas.App.Services;
using Kiyas.Core;

namespace Kiyas.App.Views;

/// <summary>Görüntülerin çizildiği alan: yakınlaştırma, kaydırma, sürgü ve mercek burada.</summary>
public sealed class Viewport : Control
{
    private readonly RenderSurface _surface = new();
    private readonly List<Capture> _captures = [];
    private Session? _session;
    private ViewState? _view;
    private bool _ticking;
    private long _last;
    private Point? _pointer;
    private bool _panning, _sliding, _peeking, _saving;
    private Point _grabbed;
    private double _grabX, _grabY, _blinked;

    /// <summary>Bir dosyanın ekrandaki hücresi (ekran pikseli).</summary>
    private readonly record struct Cell(PixelRect Area, int Source);

    public Viewport()
    {
        ClipToBounds = true;
        Focusable = true;
        _surface.StatusChanged += () => Dispatcher.UIThread.Post(() => StatusChanged?.Invoke());
    }

    public event Action? StatusChanged;
    public event Action? HoverChanged;
    public string? Failure => _surface.Failure;
    public string Device => _surface.Renderer?.Description ?? "";
    /// <summary>Fare altındaki A pikseli.</summary>
    public (int X, int Y)? HoverPixel { get; private set; }
    /// <summary>Son saniyede ekrana çıkan farklı kare sayısı.</summary>
    public int ShownPerSecond { get; private set; }
    private int _shownCount;
    private double _shownWindow;

    public void Attach(Session session, ViewState view)
    {
        _session = session;
        _view = view;
        view.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(ViewState.Blink)) Wake();
            InvalidateVisual();
            UpdateHover();
        };
        session.WakeRequested += Wake;
        session.FramesChanged += () => { _shownCount++; InvalidateVisual(); UpdateHover(); };
        session.ItemsChanged += () => { InvalidateVisual(); UpdateHover(); };
    }

    public Task<CapturedImage> Capture(int source)
    {
        var capture = new Capture(source);
        _captures.Add(capture);
        InvalidateVisual();
        return capture.Result;
    }

    /// <summary>Ekrandaki görünüm, sürgü çizgisi ve dosya adlarıyla birlikte.</summary>
    public async Task<CapturedImage> CaptureWithLabels()
    {
        _saving = true; // mercek kaydedilmez
        try
        {
            var scene = await Capture(-1);
            using var layer = new Avalonia.Media.Imaging.RenderTargetBitmap(new PixelSize(scene.Width, scene.Height), new Vector(96 * Dpi, 96 * Dpi));
            using (var context = layer.CreateDrawingContext()) DrawOverlay(context, new Rect(Bounds.Size));
            return ImageFile.Merge(scene, layer);
        }
        finally
        {
            _saving = false;
            InvalidateVisual();
        }
    }

    private void Wake()
    {
        if (_ticking || TopLevel.GetTopLevel(this) is not { } top) return;
        _ticking = true;
        _last = Stopwatch.GetTimestamp();
        top.RequestAnimationFrame(Frame);
    }

    private void Frame(TimeSpan _)
    {
        if (_session == null || _view == null) { _ticking = false; return; }
        var now = Stopwatch.GetTimestamp();
        var elapsed = Stopwatch.GetElapsedTime(_last, now).TotalSeconds;
        _last = now;
        _session.Tick(elapsed);
        _shownWindow += elapsed;
        if (_shownWindow >= 1)
        {
            ShownPerSecond = (int)Math.Round(_shownCount / _shownWindow);
            _shownCount = 0;
            _shownWindow = 0;
        }

        if (_view.Blink && _view.Mode == ViewMode.Flip && _session.Items.Count > 1)
        {
            _blinked += elapsed;
            if (_blinked >= 0.6)
            {
                _blinked = 0;
                _view.Flip = _view.Flip == 0 ? Against : 0;
            }
        }

        var more = _session.NeedsTicks || _view.Blink && _view.Mode == ViewMode.Flip;
        if (more && TopLevel.GetTopLevel(this) is { } top) top.RequestAnimationFrame(Frame);
        else _ticking = false;
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        if (_session?.NeedsTicks == true) Wake();
    }

    private double Dpi => TopLevel.GetTopLevel(this)?.RenderScaling ?? 1;
    private PixelSize Pixels => new((int)Math.Round(Bounds.Width * Dpi), (int)Math.Round(Bounds.Height * Dpi));
    private int Against => _session == null || _session.Items.Count < 2 ? 0 : Math.Clamp(_view!.Against, 1, _session.Items.Count - 1);

    private ImageShape Reference => _session!.A!.Shape;

    // ---- yerleşim ----

    private List<Cell> Cells()
    {
        var size = Pixels;
        var full = new PixelRect(0, 0, size.Width, size.Height);
        var count = _session!.Items.Count;
        if (_view!.Mode != ViewMode.SideBySide || count < 2) return [new Cell(full, 0)];
        const int gap = 2;
        var best = (Scale: 0.0, Columns: count);
        for (var columns = 1; columns <= count; columns++)
        {
            var rows = (count + columns - 1) / columns;
            var scale = Math.Min((size.Width - gap * (columns - 1.0)) / columns / Reference.DisplayWidth, (size.Height - gap * (rows - 1.0)) / rows / Reference.DisplayHeight);
            if (scale > best.Scale * 1.0001) best = (scale, columns);
        }

        var cells = new List<Cell>();
        var rowCount = (count + best.Columns - 1) / best.Columns;
        for (var i = 0; i < count; i++)
        {
            int c = i % best.Columns, r = i / best.Columns;
            int x0 = (size.Width + gap) * c / best.Columns, x1 = (size.Width + gap) * (c + 1) / best.Columns - gap;
            int y0 = (size.Height + gap) * r / rowCount, y1 = (size.Height + gap) * (r + 1) / rowCount - gap;
            cells.Add(new Cell(new PixelRect(x0, y0, Math.Max(1, x1 - x0), Math.Max(1, y1 - y0)), i));
        }

        return cells;
    }

    private double FitZoom(PixelRect area) => Math.Min(area.Width / Reference.DisplayWidth, area.Height / Reference.DisplayHeight);

    /// <summary>Ekran pikseli / A pikseli; "sığdır" seçiliyken alana göre hesaplanır.</summary>
    public double EffectiveZoom
    {
        get
        {
            if (_session?.A == null || Bounds.Width < 1) return 1;
            return _view!.Fit ? FitZoom(Cells()[0].Area) : _view.Zoom;
        }
    }

    private (double X, double Y) Centre => _view!.Fit
        ? (Reference.DisplayWidth / 2, Reference.DisplayHeight / 2) : (_view.CenterX, _view.CenterY);

    private Layer Place(LayerKind kind, int source, PixelRect clip, double originX, double originY, double zoom, double centreX, double centreY)
    {
        var item = _session!.Items[source];
        var place = kind == LayerKind.Image ? Fitting.Fit(Reference, item.Shape, item.Fit) : new Placement(0, 0, Reference.DisplayWidth, Reference.DisplayHeight);
        var shape = kind == LayerKind.Image ? item.Shape : Reference;
        double x = originX + (place.X - centreX) * zoom, y = originY + (place.Y - centreY) * zoom;
        // Tam piksele oturtulmazsa 1:1 görünüm yumuşar.
        return new Layer(kind, source, clip, Math.Round(x), Math.Round(y), zoom * place.Width / shape.Width, zoom * place.Height / shape.Height, _view!.Grid);
    }

    private List<Layer> Layers()
    {
        var layers = new List<Layer>();
        var size = Pixels;
        var zoom = EffectiveZoom;
        var (cx, cy) = Centre;
        var count = _session!.Items.Count;
        var full = new PixelRect(0, 0, size.Width, size.Height);

        void Add(LayerKind kind, int source, PixelRect clip, PixelRect area) =>
            layers.Add(Place(kind, source, clip, area.X + area.Width / 2.0, area.Y + area.Height / 2.0, zoom, cx, cy));

        var difference = _view!.Heat ? LayerKind.Heat : LayerKind.Difference;
        if (count == 1) Add(LayerKind.Image, 0, full, full);
        else
        {
            switch (_view.Mode)
            {
                case ViewMode.SideBySide:
                    foreach (var cell in Cells()) Add(LayerKind.Image, cell.Source, cell.Area, cell.Area);
                    break;
                case ViewMode.Difference:
                    Add(difference, Against, full, full);
                    break;
                case ViewMode.Flip:
                    Add(LayerKind.Image, Math.Min(_view.Flip, count - 1), full, full);
                    break;
                default:
                    if (_view.SplitHorizontal)
                    {
                        var y = (int)Math.Round(size.Height * _view.Split);
                        Add(LayerKind.Image, 0, new PixelRect(0, 0, size.Width, y), full);
                        Add(LayerKind.Image, Against, new PixelRect(0, y, size.Width, size.Height - y), full);
                    }
                    else
                    {
                        var x = (int)Math.Round(size.Width * _view.Split);
                        Add(LayerKind.Image, 0, new PixelRect(0, 0, x, size.Height), full);
                        Add(LayerKind.Image, Against, new PixelRect(x, 0, size.Width - x, size.Height), full);
                    }

                    break;
            }
        }

        // Bütün bölmeler aynı yeri gösterir; imlecin altındaki piksel her birinin ortasındadır.
        foreach (var cell in LoupeCells())
            if (ImageAt(_pointer!.Value) is { } at)
                layers.Add(Place(LayerKind.Image, cell.Source, cell.Area, cell.Area.X + cell.Area.Width / 2.0, cell.Area.Y + cell.Area.Height / 2.0, LoupeZoom(_view.LoupePower), at.X, at.Y));

        return layers;
    }

    // ---- mercek ----

    /// <summary>Mercek düğmeyle açık tutulur ya da sağ tuş basılıyken görünür.</summary>
    private bool LoupeOpen => _view!.Loupe || _peeking;

    private double NaturalLoupeZoom => Math.Max(EffectiveZoom * 4, 6);

    /// <summary>Merceğin büyütmesi (ekran pikseli / A pikseli). Görünümden hep daha yakındır.</summary>
    private double LoupeZoom(double power) => Math.Clamp(NaturalLoupeZoom * power, EffectiveZoom * 1.5, Math.Max(EffectiveZoom * 4, 64));

    /// <summary>Mercekteki dosyalar: yan yana görünümde hepsi, ötekilerde A ile karşılaştırılan.</summary>
    private int[] LoupeSources()
    {
        var count = _session!.Items.Count;
        if (count == 1) return [0];
        if (_view!.Mode == ViewMode.SideBySide) return [.. Enumerable.Range(0, count)];
        return [0, _view.Mode == ViewMode.Flip && _view.Flip > 0 ? Math.Min(_view.Flip, count - 1) : Against];
    }

    /// <summary>Merceğin dosya başına bir bölmesi; mercek görünmüyorsa boş.</summary>
    private List<Cell> LoupeCells()
    {
        if (!LoupeOpen || _saving || _panning || _sliding || _pointer is not { } p || ImageAt(p) == null) return [];
        var sources = LoupeSources();
        var size = Pixels;
        const int gap = 2;
        var scale = _view!.LoupeSize * Dpi;
        var column = (int)Math.Min((sources.Length == 1 ? 440 : 220) * scale, (size.Width - 16.0) / sources.Length);
        // Yarıdan kısa kaldıkça imlecin ya altına ya üstüne sığar, baktığın yeri örtmez.
        var height = (int)Math.Min(230 * scale, size.Height / 2.0 - 36 * Dpi);
        if (column < 40 || height < 40) return [];
        int width = column * sources.Length - gap, away = (int)(28 * Dpi);
        int x = Math.Clamp((int)(p.X * Dpi) - width / 2, 8, Math.Max(8, size.Width - width - 8)), y = (int)(p.Y * Dpi) + away;
        if (y + height > size.Height - 8) y = (int)(p.Y * Dpi) - height - away;
        return [.. sources.Select((source, i) => new Cell(new PixelRect(x + i * column, Math.Max(8, y), column - gap, height), source))];
    }

    private void DrawLoupe(DrawingContext context)
    {
        if (LoupeCells() is not { Count: > 0 } cells) return;
        PixelRect first = cells[0].Area, last = cells[^1].Area;
        var frame = new Rect(first.X / Dpi, first.Y / Dpi, (last.Right - first.X) / Dpi, first.Height / Dpi);
        var zoom = LoupeZoom(_view!.LoupePower);

        // Büyütülen yerin görüntüdeki sınırı.
        var shrink = EffectiveZoom / zoom / Dpi;
        var half = new Vector(first.Width * shrink / 2, first.Height * shrink / 2);
        var picked = new Rect(_pointer!.Value - half, _pointer.Value + half);
        context.DrawRectangle(null, SplitShade, picked);
        context.DrawRectangle(null, SplitPen, picked);

        context.DrawRectangle(null, SplitPen, new RoundedRect(frame.Inflate(1), 3));
        foreach (var cell in cells)
        {
            var left = cell.Area.X / Dpi;
            if (cell != cells[0]) context.DrawLine(SplitPen, new Point(left - 1 / Dpi, frame.Y), new Point(left - 1 / Dpi, frame.Bottom));
            if (cells.Count > 1) Badge(context, "ABCD"[cell.Source].ToString(), FileColors.Brush(cell.Source), new Point(left + 8, frame.Y + 8), false, 40);
        }

        Badge(context, $"%{Math.Round(zoom * 100)}", null, new Point(frame.X + 8, frame.Bottom - 31), false, 100);
    }

    // ---- çizim ----

    public override void Render(DrawingContext context)
    {
        var area = new Rect(Bounds.Size);
        context.FillRectangle(Brushes.Transparent, area);
        if (_session?.A == null || _view == null || area.Width < 2 || area.Height < 2) return;
        var size = Pixels;
        var layers = Layers();
        var scene = new Scene
        {
            Sources = Sources(),
            Layers = [.. layers],
            Channel = _view.Channel,
            ToneMap = _view.ToneMap,
            LumaOnly = _view.LumaOnly,
            Gain = _view.Gain,
            Exposure = Math.Pow(2, _view.ExposureStops),
            Gamma = _view.Gamma,
            NearestFrom = _view.Smooth ? double.MaxValue : 2,
        };
        scene.Captures.AddRange(_captures);
        _captures.Clear();
        context.Custom(new SceneOperation(_surface, scene, new Rect(0, 0, size.Width / Dpi, size.Height / Dpi), size));
        DrawOverlay(context, area);
    }

    private SceneSource?[] Sources()
    {
        var shown = _session!.Shown;
        var sources = new SceneSource?[_session.Items.Count];
        for (var i = 0; i < sources.Length; i++)
        {
            if (i >= shown.Count || shown[i] is not { } frame) continue;
            var item = _session.Items[i];
            sources[i] = new SceneSource(frame.AddRef(), item.Source.Color, item.Turn, Fitting.Fit(Reference, item.Shape, item.Fit));
        }

        return sources;
    }

    private static readonly IBrush LabelBack = new SolidColorBrush(Color.FromArgb(0xC8, 0x14, 0x14, 0x16));
    private static readonly IPen SplitPen = new Pen(Brushes.White, 1.5);
    private static readonly IPen SplitShade = new Pen(new SolidColorBrush(Color.FromArgb(0x70, 0, 0, 0)), 4);

    private void DrawOverlay(DrawingContext context, Rect area)
    {
        var count = _session!.Items.Count;
        if (count > 1 && _view!.Mode == ViewMode.Slider)
        {
            var vertical = !_view.SplitHorizontal;
            var at = vertical ? Math.Round(area.Width * _view.Split * Dpi) / Dpi : Math.Round(area.Height * _view.Split * Dpi) / Dpi;
            Point from = vertical ? new(at, 0) : new(0, at), to = vertical ? new(at, area.Height) : new(area.Width, at);
            context.DrawLine(SplitShade, from, to);
            context.DrawLine(SplitPen, from, to);
            var knob = vertical ? new Point(at, area.Height / 2) : new Point(area.Width / 2, at);
            context.DrawEllipse(LabelBack, SplitPen, knob, 15, 15);
            for (var side = -1; side <= 1; side += 2)
            {
                var tip = vertical ? knob + new Vector(side * 8.5, 0) : knob + new Vector(0, side * 8.5);
                var a = vertical ? knob + new Vector(side * 4.5, -4) : knob + new Vector(-4, side * 4.5);
                var b = vertical ? knob + new Vector(side * 4.5, 4) : knob + new Vector(4, side * 4.5);
                context.DrawLine(SplitPen, a, tip);
                context.DrawLine(SplitPen, b, tip);
            }

            if (_view.Labels)
            {
                Label(context, 0, new Point(12, 12), false, vertical ? at - 24 : area.Width - 24);
                Label(context, Against, vertical ? new Point(area.Width - 12, 12) : new Point(12, at + 12), vertical, vertical ? area.Width - at - 24 : area.Width - 24);
            }
        }
        else if (_view!.Labels)
        {
            if (_view.Mode == ViewMode.SideBySide && count > 1)
                foreach (var cell in Cells()) Label(context, cell.Source, new Point(cell.Area.X / Dpi + 12, cell.Area.Y / Dpi + 12), false, cell.Area.Width / Dpi - 24);
            else if (_view.Mode == ViewMode.Difference && count > 1)
                Badge(context, $"|A − {"ABCD"[Against]}|" + (_view.Gain > 1 ? $"  ×{_view.Gain:0.#}" : ""), Brushes.White, new Point(12, 12), false, 400);
            else
                Label(context, count > 1 ? Math.Min(_view.Flip, count - 1) : 0, new Point(12, 12), false, area.Width - 24);
        }

        DrawLoupe(context);
    }

    private void Label(DrawingContext context, int index, Point at, bool right, double room)
    {
        if (room < 60) return;
        var item = _session!.Items[index];
        Badge(context, $"{item.Letter}  {item.Name}", FileColors.Brush(index), at, right, room);
    }

    /// <param name="letter">Baştaki dosya harfinin rengi; harf yoksa null.</param>
    private static void Badge(DrawingContext context, string text, IBrush? letter, Point at, bool right, double room)
    {
        var layout = new FormattedText(text, System.Globalization.CultureInfo.CurrentCulture, FlowDirection.LeftToRight,
            new Typeface(FontFamily.Parse("fonts:Inter#Inter"), FontStyle.Normal, FontWeight.Medium), 12, Brushes.White)
        { MaxTextWidth = Math.Max(20, room - 16), MaxLineCount = 1, Trimming = TextTrimming.CharacterEllipsis };
        if (letter != null)
        {
            layout.SetForegroundBrush(letter, 0, 1);
            layout.SetFontWeight(FontWeight.Bold, 0, 1);
        }

        double w = layout.Width + 16, h = layout.Height + 8;
        var origin = right ? new Point(at.X - w, at.Y) : at;
        context.DrawRectangle(LabelBack, null, new RoundedRect(new Rect(origin, new Size(w, h)), 6));
        context.DrawText(layout, origin + new Vector(8, 4));
    }

    // ---- fare ----

    /// <summary>Ekrandaki noktanın A görüntüsündeki yeri (kare piksel birimi).</summary>
    private Point? ImageAt(Point p)
    {
        if (_session?.A == null) return null;
        double x = p.X * Dpi, y = p.Y * Dpi;
        foreach (var cell in Cells())
        {
            if (!cell.Area.Contains(new PixelPoint((int)x, (int)y))) continue;
            var (cx, cy) = Centre;
            var zoom = EffectiveZoom;
            var ix = cx + (x - (cell.Area.X + cell.Area.Width / 2.0)) / zoom;
            var iy = cy + (y - (cell.Area.Y + cell.Area.Height / 2.0)) / zoom;
            return new Point(ix, iy);
        }

        return null;
    }

    private void UpdateHover()
    {
        (int, int)? pixel = null;
        if (_pointer is { } p && ImageAt(p) is { } at && at.X >= 0 && at.Y >= 0 && at.X < Reference.DisplayWidth && at.Y < Reference.DisplayHeight)
            pixel = ((int)(at.X / Reference.SampleAspect), (int)at.Y);
        HoverPixel = pixel;
        HoverChanged?.Invoke();
    }

    private bool NearSplit(Point p)
    {
        if (_session?.Items.Count < 2 || _view!.Mode != ViewMode.Slider) return false;
        var distance = _view.SplitHorizontal ? p.Y - Bounds.Height * _view.Split : p.X - Bounds.Width * _view.Split;
        return Math.Abs(distance) < 14;
    }

    private void MoveSplit(Point p) => _view!.Split = Math.Clamp(_view.SplitHorizontal ? p.Y / Bounds.Height : p.X / Bounds.Width, 0, 1);

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        Focus();
        if (_session?.A == null) return;
        var point = e.GetCurrentPoint(this);
        if (point.Properties.IsLeftButtonPressed && e.ClickCount == 2)
        {
            if (_view!.Fit) ZoomTo(1, point.Position);
            else _view.Fit = true;
            return;
        }

        _pointer = point.Position;
        if (point.Properties.IsRightButtonPressed) _peeking = true;
        else if (point.Properties.IsLeftButtonPressed && NearSplit(point.Position) && !_view!.SplitFollowsMouse) _sliding = true;
        else if (point.Properties.IsLeftButtonPressed || point.Properties.IsMiddleButtonPressed)
        {
            _panning = true;
            _grabbed = point.Position;
            (_grabX, _grabY) = Centre;
        }

        e.Pointer.Capture(this);
        InvalidateVisual();
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        if (_session?.A == null || _view == null) return;
        var p = e.GetPosition(this);
        _pointer = p;
        if (_sliding) MoveSplit(p);
        else if (_panning)
        {
            var moved = p - _grabbed;
            if (_view.Fit)
            {
                if (Math.Abs(moved.X) + Math.Abs(moved.Y) < 4) return;
                Unfit();
            }

            _view.CenterX = Limit(_grabX - moved.X * Dpi / _view.Zoom, Reference.DisplayWidth);
            _view.CenterY = Limit(_grabY - moved.Y * Dpi / _view.Zoom, Reference.DisplayHeight);
        }
        else if (_view.SplitFollowsMouse && _view.Mode == ViewMode.Slider) MoveSplit(p);

        Cursor = _sliding || !_view.SplitFollowsMouse && NearSplit(p)
            ? new Cursor(_view.SplitHorizontal ? StandardCursorType.SizeNorthSouth : StandardCursorType.SizeWestEast)
            : _panning ? new Cursor(StandardCursorType.SizeAll) : Cursor.Default;
        if (LoupeOpen) InvalidateVisual();
        UpdateHover();
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        e.Pointer.Capture(null);
        LetGo();
    }

    /// <summary>Tuş basılıyken başka pencereye geçilirse bırakma olayı gelmez.</summary>
    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
    {
        base.OnPointerCaptureLost(e);
        LetGo();
    }

    private void LetGo()
    {
        _sliding = _panning = _peeking = false;
        InvalidateVisual();
    }

    protected override void OnPointerExited(PointerEventArgs e)
    {
        base.OnPointerExited(e);
        if (_sliding || _panning || _peeking) return;
        _pointer = null;
        UpdateHover();
        if (_view?.Loupe == true) InvalidateVisual();
    }

    protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
    {
        base.OnPointerWheelChanged(e);
        bool shift = e.KeyModifiers.HasFlag(KeyModifiers.Shift), ctrl = e.KeyModifiers.HasFlag(KeyModifiers.Control);
        // Shift basılıyken tekerlek yatay da bildirilebilir.
        var turn = e.Delta.Y == 0 && shift ? e.Delta.X : e.Delta.Y;
        if (_session?.A == null || _view == null || turn == 0) return;
        var factor = Math.Pow(1.25, turn);
        if (LoupeOpen && shift) _view.LoupeSize = Math.Clamp(_view.LoupeSize * factor, 0.6, 2.5);
        else if (_peeking || LoupeOpen && ctrl) _view.LoupePower = LoupeZoom(_view.LoupePower * factor) / NaturalLoupeZoom;
        else ZoomTo(EffectiveZoom * factor, e.GetPosition(this));
        e.Handled = true;
    }

    private static double Limit(double value, double size) => Math.Clamp(value, -size * 0.1, size * 1.1);

    private void Unfit()
    {
        var zoom = EffectiveZoom;
        var (x, y) = Centre;
        _view!.Zoom = zoom;
        _view.CenterX = x;
        _view.CenterY = y;
        _view.Fit = false;
    }

    /// <summary>Verilen nokta yerinde kalacak biçimde yakınlaştırır; nokta yoksa görünümün ortası.</summary>
    public void ZoomTo(double zoom, Point? anchor = null)
    {
        if (_session?.A == null) return;
        var cell = Cells()[0].Area;
        var fit = FitZoom(cell);
        zoom = Math.Clamp(zoom, Math.Min(fit, 1) * 0.25, 64);
        // Tekerlekle %100'den geçerken tam 1:1'e otur.
        var before = EffectiveZoom;
        if (before < 0.985 && zoom > 1.015 && zoom < 1.4 || before > 1.015 && zoom < 0.985 && zoom > 0.7) zoom = 1;
        var at = anchor is { } p ? ImageAt(p) : null;
        Unfit();
        if (at is { } fixedPoint)
        {
            _view!.CenterX = Limit(fixedPoint.X + (_view.CenterX - fixedPoint.X) * before / zoom, Reference.DisplayWidth);
            _view.CenterY = Limit(fixedPoint.Y + (_view.CenterY - fixedPoint.Y) * before / zoom, Reference.DisplayHeight);
        }

        _view!.Zoom = zoom;
    }
}

public static class FileColors
{
    public static readonly Color[] Colors = [Color.Parse("#4CC2FF"), Color.Parse("#FFA24C"), Color.Parse("#8FD694"), Color.Parse("#C79BFF")];
    private static readonly IBrush[] Brushes = [.. Colors.Select(c => new SolidColorBrush(c))];
    public static IBrush Brush(int index) => Brushes[Math.Clamp(index, 0, 3)];
}
