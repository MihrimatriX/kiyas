using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Kiyas.App.Services;
using Kiyas.Core;

namespace Kiyas.App.Views;

public sealed partial class MainWindow : Window
{
    private readonly MainModel _model = new();
    private readonly Control[] _panels;
    private readonly AlignPanel _align;

    public MainWindow()
    {
        InitializeComponent();
        DataContext = _model;
        Width = _model.Settings.Width;
        Height = _model.Settings.Height;
        if (_model.Settings.Maximized) WindowState = WindowState.Maximized;
        _panels = [new InfoPanel(_model), new MeasurePanel(_model), _align = new AlignPanel(_model), new ScopesPanel(_model)];
        foreach (var panel in _panels) PanelHost.Children.Add(panel);

        View.Attach(_model.Session, _model.View);
        Time.Attach(_model);
        Audio.Attach(_model);
        Time.Measured = _model.Measure.Lines;
        var measured = false;
        _model.Measure.Changed += () =>
        {
            // İlk sonuç gelince çizelge kalite eğrisine geçer; sonrasında kullanıcının seçimi kalır.
            var has = _model.Measure.Results.Count > 0;
            if (has && !measured && Time.Kind < GraphKind.Vmaf) Time.Show(_model.Measure.Lines(GraphKind.Vmaf).Count > 0 ? GraphKind.Vmaf : GraphKind.Ssim);
            measured = has;
            Time.Rebuild();
        };
        Start.OpenRequested += async () => await OpenDialog(true);
        Start.RecentRequested += async files => await _model.Open(files, true);
        Start.ShowRecent(_model.Settings);

        View.StatusChanged += () =>
        {
            FailureBox.IsVisible = View.Failure != null;
            FailureText.Text = View.Failure;
        };
        View.HoverChanged += () => Pixels.Update(_model.Session, _model.View.Inspect ? View.HoverPixel : null);
        _model.PropertyChanged += (_, e) => { if (e.PropertyName is nameof(MainModel.Tab) or nameof(MainModel.PanelOpen) or nameof(MainModel.HasFiles)) UpdatePanels(); };
        _model.View.PropertyChanged += (_, _) => UpdateToolbar();
        _model.Session.PropertyChanged += (_, e) => UpdateTransport(e.PropertyName);
        _model.Session.ItemsChanged += () => { UpdateToolbar(); UpdateTransport(null); Start.ShowRecent(_model.Settings); };
        View.SizeChanged += (_, _) => UpdateToolbar();
        ChannelBox.SelectedIndex = 0;
        ChannelBox.SelectionChanged += (_, _) => _model.View.Channel = (Rendering.ChannelView)Math.Max(0, ChannelBox.SelectedIndex);
        HardwareBox.IsVisible = HardwareLine.IsVisible = OperatingSystem.IsWindows();
        SpeedBox.SelectedIndex = 3;
        SpeedBox.SelectionChanged += (_, _) => { if (SpeedBox.SelectedItem is ComboBoxItem { Tag: string tag }) _model.Session.Speed = double.Parse(tag, System.Globalization.CultureInfo.InvariantCulture); };

        AddHandler(DragDrop.DragOverEvent, DragOverWindow);
        AddHandler(DragDrop.DragLeaveEvent, (_, _) => DropHint.IsVisible = false);
        AddHandler(DragDrop.DropEvent, DropFiles);
        AddHandler(KeyDownEvent, Keys, RoutingStrategies.Tunnel);
        UpdatePanels();
        UpdateToolbar();
        UpdateTransport(null);
        Opened += async (_, _) =>
        {
            if (Program.Files.Length > 0) await _model.Open(Program.Files, true);
            if (Environment.GetEnvironmentVariable("KIYAS_DENEME") is { Length: > 0 } script) _ = new TestDriver(this, _model).Run(script);
        };
        Closing += (_, _) =>
        {
            _model.Settings.Maximized = WindowState == WindowState.Maximized;
            if (WindowState == WindowState.Normal) (_model.Settings.Width, _model.Settings.Height) = (Width, Height);
        };
        Closed += (_, _) => { Audio.Close(); _model.Dispose(); };
    }

    internal Viewport Canvas => View;
    internal Timeline Graph => Time;
    internal AlignPanel Align => _align;
    internal AudioControl Sound => Audio;

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == WindowStateProperty && MaximizeIcon != null)
            MaximizeIcon.Data = (Geometry)Application.Current!.FindResource(WindowState == WindowState.Maximized ? "IconRestore" : "IconMaximize")!;
    }

    private void UpdatePanels()
    {
        SidePanel.IsVisible = _model.PanelOpen && _model.HasFiles;
        for (var i = 0; i < _panels.Length; i++) _panels[i].IsVisible = i == (int)_model.Tab;
    }

    private void UpdateToolbar()
    {
        var view = _model.View;
        SliderOptions.IsVisible = view.Mode == ViewMode.Slider && _model.CanCompare;
        DifferenceOptions.IsVisible = view.Mode == ViewMode.Difference && _model.CanCompare;
        FlipOptions.IsVisible = view.Mode == ViewMode.Flip && _model.CanCompare;
        AgainstBox.IsVisible = _model.HasMany && view.Mode is ViewMode.Slider or ViewMode.Difference && _model.HasMany;
        FlipName.Text = _model.Items.Count > view.Flip ? _model.Items[view.Flip].Letter : "";
        FlipName.Foreground = FileColors.Brush(view.Flip);
        ZoomText.Content = $"%{Math.Round(View.EffectiveZoom * 100)}";
    }

    private void UpdateTransport(string? property)
    {
        var session = _model.Session;
        if (property is null or nameof(Session.Position) or nameof(Session.Duration) or nameof(Session.ShownTime))
        {
            TimeText.Text = Format.Time(session.Position);
            var lead = session.Items.FirstOrDefault(i => !i.IsImage);
            var index = session.Items.IndexOf(lead!);
            var text = $"/ {Format.Time(session.Duration)}";
            if (lead != null && lead.Source.FrameDuration > 0)
            {
                text += $"   kare {(long)Math.Round((session.Position + lead.Offset) / lead.Source.FrameDuration)}";
                var types = new List<string>();
                for (var i = 0; i < session.Shown.Count; i++)
                    if (session.Shown[i] is { } frame && !session.Items[i].IsImage && frame.Type != '?') types.Add($"{session.Items[i].Letter}:{frame.Type}");
                if (types.Count > 0) text += "   " + string.Join("  ", types);
            }

            FrameText.Text = text;
        }

        if (property is null or nameof(Session.Playing))
            PlayIcon.Data = (Geometry)Application.Current!.FindResource(session.Playing ? "IconPause" : "IconPlay")!;
    }

    // ---- dosya açma ----

    private static readonly FilePickerFileType MediaFiles = new("Resim ve video")
    {
        Patterns = ["*.mp4", "*.mkv", "*.mov", "*.webm", "*.avi", "*.m4v", "*.ts", "*.m2ts", "*.mts", "*.mpg", "*.mpeg", "*.wmv", "*.flv", "*.ogv", "*.mxf", "*.y4m", "*.vob", "*.3gp", "*.hevc", "*.h264", "*.264", "*.265", "*.ivf", "*.obu",
            "*.png", "*.jpg", "*.jpeg", "*.webp", "*.avif", "*.heic", "*.heif", "*.jxl", "*.bmp", "*.tif", "*.tiff", "*.gif", "*.tga", "*.exr", "*.dpx", "*.jp2", "*.qoi", "*.psd"],
    };

    private async Task<string[]> Pick(bool many)
    {
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = many ? "Karşılaştırılacak dosyaları seç" : "Dosya seç", AllowMultiple = many, FileTypeFilter = [MediaFiles, FilePickerFileTypes.All],
        });
        return [.. files.Select(f => f.TryGetLocalPath()).OfType<string>()];
    }

    private async Task OpenDialog(bool replace) => await _model.Open(await Pick(true), replace);
    private async void AddFile(object? sender, RoutedEventArgs e) => await OpenDialog(false);
    internal async void Replace(int slot) => await _model.Open(await Pick(false), false, slot);

    private void DragOverWindow(object? sender, DragEventArgs e)
    {
        var accepts = e.DataTransfer.Contains(DataFormat.File);
        e.DragEffects = accepts ? DragDropEffects.Copy : DragDropEffects.None;
        DropHint.IsVisible = accepts;
        var adds = _model.HasFiles && _model.CanAdd && !e.KeyModifiers.HasFlag(KeyModifiers.Shift);
        DropText.Text = !_model.HasFiles ? "Açmak için bırak" : adds ? $"{"ABCD"[_model.Items.Count]} olarak eklemek için bırak (Shift: yeni karşılaştırma)" : "Yeni karşılaştırma başlatmak için bırak";
    }

    private async void DropFiles(object? sender, DragEventArgs e)
    {
        DropHint.IsVisible = false;
        var paths = (e.DataTransfer.TryGetFiles() ?? []).Select(f => f.TryGetLocalPath()).OfType<string>().Where(File.Exists).ToArray();
        await _model.Open(paths, !_model.HasFiles || !_model.CanAdd || e.KeyModifiers.HasFlag(KeyModifiers.Shift));
    }

    // ---- yakınlık ----

    private void ZoomIn(object? sender, RoutedEventArgs e) => View.ZoomTo(View.EffectiveZoom * 1.5);
    private void ZoomOut(object? sender, RoutedEventArgs e) => View.ZoomTo(View.EffectiveZoom / 1.5);
    private void ZoomFit(object? sender, RoutedEventArgs e) => _model.View.Fit = true;
    private void ZoomPreset(object? sender, RoutedEventArgs e) => View.ZoomTo(double.Parse((string)((MenuItem)sender!).Tag!, System.Globalization.CultureInfo.InvariantCulture));
    private void ResetAdjust(object? sender, RoutedEventArgs e) => (_model.View.ExposureStops, _model.View.Gamma) = (0, 1);

    private void LoopIn(object? sender, RoutedEventArgs e) => SetLoop(true);
    private void LoopOut(object? sender, RoutedEventArgs e) => SetLoop(false);

    /// <summary>Aynı yerde ikinci kez basmak sınırı kaldırır.</summary>
    private void SetLoop(bool start)
    {
        var s = _model.Session;
        var at = s.Position;
        var slack = s.FrameDuration / 2;
        if (start) s.LoopStart = s.LoopStart is { } old && Math.Abs(old - at) < slack ? null : at;
        else s.LoopEnd = s.LoopEnd is { } old && Math.Abs(old - at - s.FrameDuration) < slack ? null : at + s.FrameDuration;
        if (s.LoopStart >= s.LoopEnd) { if (start) s.LoopEnd = null; else s.LoopStart = null; }
    }

    // ---- pencere ----

    private void Minimize(object? sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;
    private void ToggleMaximize(object? sender, RoutedEventArgs e) => WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
    private void CloseWindow(object? sender, RoutedEventArgs e) => Close();

    private async void Keys(object? sender, KeyEventArgs e)
    {
        if (e.Source is TextBox) return;
        var ctrl = e.KeyModifiers.HasFlag(KeyModifiers.Control);
        var shift = e.KeyModifiers.HasFlag(KeyModifiers.Shift);
        var view = _model.View;
        var count = _model.Items.Count;
        if (ctrl && e.Key == Key.O) { e.Handled = true; await OpenDialog(!shift || count == 0); return; }
        if (count == 0) return;
        var handled = true;
        switch (e.Key)
        {
            case Key.Space: _model.TogglePlayCommand.Execute(null); break;
            case Key.Left or Key.Right when e.KeyModifiers.HasFlag(KeyModifiers.Alt):
                if (count > 1) _align.Shift(_model.Session.Items[Math.Clamp(view.Mode == ViewMode.Flip && view.Flip > 0 ? view.Flip : view.Against, 1, count - 1)], (e.Key == Key.Right ? 1 : -1) * (shift ? 10 : 1));
                break;
            case Key.M: Audio.ToggleMute(); break;
            case Key.Right when ctrl: _model.Session.JumpKeyframe(1); break;
            case Key.Left when ctrl: _model.Session.JumpKeyframe(-1); break;
            case Key.Right: _model.Session.Step(shift ? 10 : 1); break;
            case Key.Left: _model.Session.Step(shift ? -10 : -1); break;
            case Key.Home: _model.Session.Seek(_model.Session.Start); break;
            case Key.End: _model.Session.Seek(_model.Session.End - _model.Session.FrameDuration); break;
            case Key.S when ctrl: ExportView(null, new RoutedEventArgs()); break;
            case Key.S: view.Mode = ViewMode.Slider; break;
            case Key.Y: view.Mode = ViewMode.SideBySide; break;
            case Key.D: view.Mode = ViewMode.Difference; break;
            case Key.Tab when !ctrl && count > 1:
                if (view.Mode != ViewMode.Flip) view.Mode = ViewMode.Flip;
                else view.Flip = (view.Flip + 1) % count;
                break;
            case Key.F: view.Fit = !view.Fit; break;
            case Key.L: view.Loupe = !view.Loupe; break;
            case Key.P: _model.PanelOpen = !_model.PanelOpen; break;
            case Key.I: LoopIn(null, new RoutedEventArgs()); break;
            case Key.O: LoopOut(null, new RoutedEventArgs()); break;
            case Key.OemPlus or Key.Add when ctrl: ZoomIn(null, new RoutedEventArgs()); break;
            case Key.OemMinus or Key.Subtract when ctrl: ZoomOut(null, new RoutedEventArgs()); break;
            case Key.D0 when ctrl: view.Fit = true; break;
            case Key.D1 when ctrl: View.ZoomTo(1); break;
            case Key.D2 when ctrl: View.ZoomTo(2); break;
            case Key.D4 when ctrl: View.ZoomTo(4); break;
            case Key.D8 when ctrl: View.ZoomTo(8); break;
            case >= Key.D1 and <= Key.D4 when !ctrl:
                var pick = e.Key - Key.D1;
                if (pick >= count) break;
                if (view.Mode == ViewMode.Flip) view.Flip = pick;
                else if (pick > 0) view.Against = pick;
                break;
            case Key.F11: WindowState = WindowState == WindowState.FullScreen ? WindowState.Normal : WindowState.FullScreen; break;
            case Key.Escape when WindowState == WindowState.FullScreen: WindowState = WindowState.Normal; break;
            default: handled = false; break;
        }

        e.Handled = handled;
    }

    // ---- dışa aktarma ----

    private async Task<string?> PickTarget(string title, string name, string extension, string kind)
    {
        var folder = _model.Session.A is { } a ? await StorageProvider.TryGetFolderFromPathAsync(new Uri(Path.GetDirectoryName(a.Path)!)) : null;
        var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = title, SuggestedFileName = name, DefaultExtension = extension, SuggestedStartLocation = folder, FileTypeChoices = [new FilePickerFileType(kind) { Patterns = ["*." + extension] }],
        });
        return file?.TryGetLocalPath();
    }

    /// <summary>Dosya adına giren an: 0.05,125 gibi; resimde boş.</summary>
    private string Moment => _model.HasVideo ? " " + Format.Time(_model.Session.ShownTime).Replace(':', '.') : "";
    private string BaseName => string.Join(" - ", _model.Items.Select(i => Path.GetFileNameWithoutExtension(i.Name)).Distinct().Take(2));

    private async Task Export(Func<Task<string?>> work)
    {
        if (!_model.HasFiles) return;
        _model.Session.Playing = false;
        try
        {
            if (await work() is { } done) _model.Say($"Kaydedildi: {Path.GetFileName(done)}");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException or OutOfMemoryException) { _model.Say("Kaydedilemedi: " + e.Message, true); }
    }

    private async void ExportView(object? sender, RoutedEventArgs e) => await Export(async () =>
    {
        if (await PickTarget("Görünümü kaydet", BaseName + Moment + ".png", "png", "PNG resmi") is not { } path) return null;
        await SaveView(path);
        return path;
    });

    internal async Task SaveView(string path) => await ImageFile.SavePng(path, await View.CaptureWithLabels());

    private async void ExportFrames(object? sender, RoutedEventArgs e) => await Export(async () =>
    {
        var folders = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = "Karelerin kaydedileceği klasör" });
        return folders.FirstOrDefault()?.TryGetLocalPath() is { } folder ? await SaveFrames(folder) : null;
    });

    internal async Task<string> SaveFrames(string folder)
    {
        var last = folder;
        for (var i = 0; i < _model.Items.Count; i++)
        {
            var item = _model.Items[i];
            last = Path.Combine(folder, $"{item.Letter} {Path.GetFileNameWithoutExtension(item.Name)}{(item.IsImage ? "" : Moment)}.png");
            await ImageFile.SavePng(last, await View.Capture(i));
        }

        return last;
    }

    private async void ExportHtml(object? sender, RoutedEventArgs e) => await Export(async () =>
    {
        if (await PickTarget("Sürgülü sayfayı kaydet", BaseName + Moment + ".html", "html", "HTML sayfası") is not { } path) return null;
        await SaveHtml(path);
        return path;
    });

    internal async Task SaveHtml(string path)
    {
        var a = _model.Session.A!;
        var entries = new List<HtmlExport.Entry>();
        var unscored = _model.Session.Items.Skip(1).Any(i => !_model.Measure.Results.ContainsKey(i) && !_model.Measure.Stills.ContainsKey(i));
        if (unscored && !_model.Measure.Running) await _model.Measure.MeasureStill();
        foreach (var item in _model.Session.Items.ToList())
        {
            var info = item.Info;
            var detail = string.Join(", ", new[] { info.Codec, $"{item.Shape.Width} × {item.Shape.Height}", info.BitDepth > 8 ? info.BitDepth + " bit" : "", Format.Size(info.FileSize), item.IsImage ? "" : Format.Rate(info.VideoBitrate > 0 ? info.VideoBitrate : info.TotalBitrate) }.Where(t => t.Length > 0));
            var score = _model.Measure.Results.TryGetValue(item, out var r)
                ? string.Join(", ", new[] { r.Vmaf is { Count: > 0 } v ? "VMAF " + Format.Number(v.Mean, "0.0") : "", "PSNR " + Format.Number(r.Psnr.Mean, "0.0"), "SSIM " + Format.Number(r.Ssim.Mean, "0.0000") }.Where(t => t.Length > 0))
                : _model.Measure.Stills.TryGetValue(item, out var s) ? $"SSIMULACRA2 {Format.Number(s.Ssimulacra2, "0.0")}, PSNR {Format.Number(s.Psnr, "0.0")}, SSIM {Format.Number(s.Ssim, "0.0000")}" : "";
            entries.Add(new HtmlExport.Entry(item.Letter, item.Name, detail, await View.Capture(item.Index), Fitting.Fit(a.Shape, item.Shape, item.Fit), score));
        }

        await HtmlExport.Save(path, "Kıyas: " + string.Join(", ", _model.Items.Select(i => i.Name)), a.Shape, entries, _model.HasVideo ? Format.Time(_model.Session.ShownTime) : null);
    }
}
